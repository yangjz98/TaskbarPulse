'use strict';
/**
 * gpt_bridge.js — ChatGPT/Codex 桌面版 → TaskbarPulse 完成通知桥
 *
 * 原理：ChatGPT 桌面版的对话/任务由本地 Codex 内核落盘在 ~/.codex：
 *   - thread_history_1.sqlite: thread_turns(status, completed_at, final_agent_item_id)
 *                              + thread_items(item_json 里有回复正文)
 *   - state_5.sqlite: threads(id, title) —— 会话标题
 * 本脚本每 POLL_MS 轮询一次（只读复制 db+wal 到临时目录再查，绝不锁写者），
 * 发现新的 completed/failed/interrupted 轮次就向 TaskbarPulse inbox 发布事件。
 *
 * 注意：chatgpt.com 网页式“聊天模式”的消息本体在服务器端，本地没有可解析的
 * 完成记录；能接的是这个 App 里所有走 Codex 线程的对话（含 Work/任务）。
 * doubao 走独立的 doubao_bridge.js（日志流解析）。
 */

const fs = require('fs');
const path = require('path');
const os = require('os');
const { execFileSync } = require('child_process');

const HOME = os.homedir();
const CODEX_HOME = process.env.CODEX_HOME || path.join(HOME, '.codex');
const SQLITE3 = process.env.SQLITE3_PATH || 'G:\\ProgramData\\anaconda3\\Library\\bin\\sqlite3.exe';
const INBOX = process.env.TASKBARPULSE_INBOX || path.join(process.env.LOCALAPPDATA || '', 'TaskbarPulse', 'inbox');
const STATE_FILE = path.join(path.dirname(INBOX), 'gpt-bridge-state.json');
const LOG_FILE = path.join(path.dirname(INBOX), 'logs', 'gpt-bridge.log');
const TMP = path.join(os.tmpdir(), 'gpt-bridge-probe');
const POLL_MS = Number(process.env.GPT_POLL_MS || 4000);
const BACKFILL_MS = Number(process.env.GPT_STARTUP_BACKFILL_MS || 120000); // 首见只看最近2分钟
const SOURCE_ID = 'chatgpt';
const SOURCE_LABEL = 'ChatGPT';
const PROCESS_NAME = 'ChatGPT';

// ---- Codex 内核日志流（logs_2.sqlite）：chatgpt.com 聊天模式轮次唯一的本地信号 ----
// feedback_log_body LIKE 'app-server event: turn/completed%' 的行 = 一轮回复收尾。
// 该库由 App 持有排他锁，只能 node 共享读；WAL 页常滞后于 db 文件头声明的 commit 数，
// 因此每次全量重扫（库小、行数少），靠 state 去重。
const LOGS_DB = path.join(CODEX_HOME, 'logs_2.sqlite');
let logsReadPos = null; // {size}
let lastLogScanMs = 0;

let cachedTitles = new Map(); // threadId -> title
let titlesLoadedAt = 0;

function log(msg) {
  const line = `${new Date().toISOString()} ${msg}\n`;
  try { fs.appendFileSync(LOG_FILE, line); } catch (_) { /* ignore */ }
}

function loadState() {
  try { return JSON.parse(fs.readFileSync(STATE_FILE, 'utf8')); } catch (_) { return {}; }
}
function saveState(s) {
  try {
    fs.mkdirSync(path.dirname(STATE_FILE), { recursive: true });
    const t = STATE_FILE + '.tmp';
    fs.writeFileSync(t, JSON.stringify(s));
    fs.renameSync(t, STATE_FILE);
  } catch (e) { log(`state save failed: ${e.message}`); }
}

// 把 db(+wal/shm) 拷到临时目录再查询，避免与写者争锁
function copyForQuery(dbPath) {
  fs.mkdirSync(TMP, { recursive: true });
  const base = path.basename(dbPath);
  const dst = path.join(TMP, base);
  fs.copyFileSync(dbPath, dst);
  for (const suffix of ['-wal', '-shm']) {
    const src = dbPath + suffix;
    if (fs.existsSync(src)) fs.copyFileSync(src, dst + suffix);
    else { try { fs.unlinkSync(dst + suffix); } catch (_) { /* noop */ } }
  }
  return dst;
}

function q(dbCopy, sql) {
  // sqlite3 默认输出即 list(|分隔)；正文列一律经 hex() 取出（无 |），文本列服务端已去换行
  let out;
  try {
    out = execFileSync(SQLITE3, [dbCopy, sql], {
      encoding: 'utf8', maxBuffer: 64 * 1024 * 1024, timeout: 15000, windowsHide: true,
    });
  } catch (e) {
    const info = `${e.message}\nstdout=${(e.stdout || '').slice(0, 200)}\nstderr=${(e.stderr || '').slice(0, 400)}`;
    throw new Error(info);
  }
  return out.split(/\r?\n/).filter((l) => l.length > 0).map((l) => l.split('|'));
}

// 单值查询：把易含换行/引号的文本列用 hex() 取出再解码
function qHex(dbCopy, sqlSelectHex) {
  const rows = q(dbCopy, sqlSelectHex);
  return rows.map((cells) => cells.map((cell) => {
    if (/^[0-9a-fA-F]+$/.test(cell) && cell.length % 2 === 0) {
      try { return Buffer.from(cell, 'hex').toString('utf8'); } catch (_) { return cell; }
    }
    return cell;
  }));
}

function loadTitles() {
  const now = Date.now();
  if (now - titlesLoadedAt < 60000 && cachedTitles.size > 0) return;
  try {
    const rows = qHex(copyForQuery(path.join(CODEX_HOME, 'state_5.sqlite')),
      `SELECT id, hex(replace(replace(coalesce(title,''), char(10), ' '), '|', '/')) FROM threads;`);
    cachedTitles = new Map(rows.map(([id, t]) => [id, (t || '').trim()]));
    titlesLoadedAt = now;
  } catch (e) { log(`titles load failed: ${e.message}`); }
}

function fetchItemText(dbCopy, itemId) {
  try {
    const rows = qHex(dbCopy,
      `SELECT hex(item_json) FROM thread_items WHERE item_id='${itemId.replace(/'/g, '')}' LIMIT 1;`);
    if (!rows.length) return '';
    const j = JSON.parse(rows[0][0]);
    let text = typeof j.text === 'string' ? j.text : '';
    if (!text && Array.isArray(j.content)) {
      text = j.content.map((c) => (typeof c === 'string' ? c : c.text || '')).join(' ');
    }
    return text;
  } catch (_) { return ''; }
}

function publish(evt) {
  fs.mkdirSync(INBOX, { recursive: true });
  const name = `evt-gpt-${Date.now()}-${Math.random().toString(36).slice(2, 8)}.json`;
  const payload = { producer: 'gpt-bridge', events: [evt] };
  const tmp = path.join(INBOX, name + '.tmp');
  fs.writeFileSync(tmp, JSON.stringify(payload));
  fs.renameSync(tmp, path.join(INBOX, name));
  log(`published turn=${evt.sessionId} title="${evt.title}" status=${evt.status}`);
}

// ---- logs_2.sqlite：WAL 感知扫描 ----
// App 持有排他写锁（CLI/copyFile 都进不去），只能 node fs 共享读；数据都在 -wal 里，
// db 文件头声明的 commit 数常滞后。做法：db+wal 拷进内存 → 按页号把 wal frame 覆盖到
// 对应 page 上 → sqlite3 CLI 查内存副本文件。每 POLL_MS 一次，成本几 MB IO。

function buildLogsSnapshot() {
  let db = fs.readFileSync(LOGS_DB); // 共享读可行（App 打开时带了 SHARE_READ）
  const walPath = LOGS_DB + '-wal';
  if (fs.existsSync(walPath)) {
    const wal = fs.readFileSync(walPath);
    if (wal.length >= 32) {
      const magic = wal.readUInt32BE(0);
      if (magic === 0x377f0682 || magic === 0x377f0683) {
        const pageSz = wal.readUInt32BE(8) || 4096;
        const frameSize = pageSz + 24;
        const frames = Math.floor((wal.length - 32) / frameSize);
        for (let i = 0; i < frames; i++) {
          const off = 32 + i * frameSize;
          const pgno = wal.readUInt32BE(off);
          if (pgno >= 1 && off + 24 + pageSz <= wal.length) {
            const need = pgno * pageSz;
            if (need > db.length) {
              const grown = Buffer.alloc(need);
              db.copy(grown, 0);
              db = grown;
            }
            wal.copy(db, (pgno - 1) * pageSz, off + 24, off + 24 + pageSz);
          }
        }
      }
    }
  }
  return db;
}

function scanLogsForTurnEnds(state) {
  if (!fs.existsSync(LOGS_DB)) return;
  let snap;
  try { snap = buildLogsSnapshot(); } catch (e) { log(`logs snapshot failed: ${e.code || e.message}`); return; }
  const tmpCopy = path.join(TMP, 'logs_snap.sqlite');
  fs.mkdirSync(TMP, { recursive: true });
  fs.writeFileSync(tmpCopy, snap);
  let rows;
  try {
    rows = q(tmpCopy,
      `SELECT id, ts, coalesce(thread_id,'') FROM logs WHERE feedback_log_body LIKE 'app-server event: turn/completed%' ORDER BY id DESC LIMIT 20;`);
  } catch (e) { log(`logs query failed: ${e.message}`); return; }
  const nowMs = Date.now();
  for (const [idStr, tsStr, threadId] of rows) {
    const key = `log#${idStr}`;
    if (state[key]) continue;
    const tsSec = Number(tsStr);
    state[key] = { ts: tsSec * 1000 };
    if (!(tsSec > 0) || nowMs - tsSec * 1000 > BACKFILL_MS) continue; // 旧事件静默基线化
    // turn/completed 行本身不带 thread_id；往回找最近的 session_loop{thread_id=...} 行
    let tid = threadId;
    if (!tid) {
      // turn/completed 行不带 thread_id；往回找最近的 session_loop{thread_id=...} 日志体
      try {
        const near = q(tmpCopy,
          `SELECT hex(feedback_log_body) FROM logs WHERE id < ${idStr} AND id > ${idStr} - 60 AND feedback_log_body LIKE '%session_loop{thread_id=%' ORDER BY id DESC LIMIT 1;`)[0];
        if (near && near[0]) {
          const body = Buffer.from(near[0], 'utf8').toString();
          const m = body.match(/session_loop\{thread_id=([0-9a-fA-F-]{36})/);
          if (m) tid = m[1];
        }
      } catch (_) {}
    }
    publish({
      source: SOURCE_ID,
      sourceLabel: SOURCE_LABEL,
      title: (tid && cachedTitles.get(tid)) || 'ChatGPT 对话',
      summary: '回复已完成',
      status: 'success',
      sessionId: tid || '',
      processName: PROCESS_NAME,
      timestamp: new Date(tsSec * 1000).toISOString(),
    });
  }
}

function tick() {
  const thDb = path.join(CODEX_HOME, 'thread_history_1.sqlite');
  if (!fs.existsSync(thDb) || !fs.existsSync(SQLITE3)) return;
  loadTitles();
  let rows;
  const thCopy = copyForQuery(thDb);
  try {
    rows = q(thCopy,
      `SELECT thread_id||'#'||turn_id, status, completed_at, duration_ms, coalesce(final_agent_item_id,'') ` +
      `FROM thread_turns WHERE status IN ('completed','failed','interrupted') AND completed_at IS NOT NULL ` +
      `ORDER BY completed_at DESC LIMIT 30;`);
  } catch (e) { log(`turn query failed: ${e.message}`); return; }

  const state = loadState();
  const nowMs = Date.now();
  let changed = false;
  // 1) Codex 线程轮次（Work/任务/自动化，含正文与标题）
  for (const [key, status, completedAtS] of rows) {
    if (state[key]) continue;
    const ts = Number(completedAtS) * 1000; // 本地时钟秒
    if (!(ts > 0)) continue;
    const fresh = nowMs - ts <= BACKFILL_MS;
    state[key] = { ts, skipped: !fresh };
    changed = true;
    if (!fresh) continue; // 旧轮次静默基线化
    const [threadId, turnId] = key.split('#');
    let summary = '';
    try {
      const full = q(thCopy,
        `SELECT status, duration_ms, coalesce(final_agent_item_id,'') FROM thread_turns ` +
        `WHERE thread_id='${threadId}' AND turn_id='${turnId}';`)[0];
      const itemId = full ? full[2] : '';
      if (itemId) summary = fetchItemText(thCopy, itemId).replace(/\s+/g, ' ').trim().slice(0, 140);
    } catch (e) { log(`item fetch failed: ${e.message}`); }
    if (!summary) summary = status === 'completed' ? '任务已完成' : `任务${status === 'failed' ? '失败' : '被中断'}`;
    const title = cachedTitles.get(threadId) || 'ChatGPT 对话';
    publish({
      source: SOURCE_ID,
      sourceLabel: SOURCE_LABEL,
      title,
      summary,
      status: status === 'completed' ? 'success' : status === 'failed' ? 'error' : 'cancelled',
      sessionId: threadId,
      processName: PROCESS_NAME,
      workingDirectory: '',
      timestamp: new Date(ts).toISOString(),
    });
  }
  // 2) chatgpt.com 聊天模式：logs_2.sqlite WAL 里的 turn/completed（无正文，通用文案）
  try { scanLogsForTurnEnds(state); changed = true; } catch (e) { log(`logs scan error: ${e.message}`); }
  if (changed) saveState(state);
}

log(`gpt-bridge started; codexHome=${CODEX_HOME}; sqlite3=${SQLITE3}; inbox=${INBOX}`);
tick();
setInterval(() => { try { tick(); } catch (e) { log(`tick error: ${e.message}`); } }, POLL_MS);
