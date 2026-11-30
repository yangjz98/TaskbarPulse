'use strict';
/**
 * doubao_bridge.js — 豆包桌面版 → TaskbarPulse 完成通知桥
 *
 * 原理：豆包桌面版（Chromium 壳）把前端遥测明文写进
 *   %LOCALAPPDATA%\Doubao\User Data\sdk_storage\log\saman_frontend_<yyyy.MMDD.N>.log
 * 每轮回复流结束时写入一行
 *   SSE_REPLY_END:\n\nend_type: 1,\n\nmsg_id: <id>,\n\nbadge_count: ...
 * 以及配对的 on_message_receiving_start/update/end 事件行（含 conversation_id、时间戳）。
 * 本脚本按字节偏移 tail 当前日志文件，解析 reply-end，发布事件。
 *
 * 限制：豆包回复正文不落地（服务器端+protobuf），通知标题只能给会话号；
 * 若日志里能读到 name/会话名则用它。end_type 2/3 同样视为一轮结束。
 */

const fs = require('fs');
const path = require('path');
const os = require('os');

const LOCAL = process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local');
const LOG_DIR = process.env.DOUBAO_LOG_DIR || path.join(LOCAL, 'Doubao', 'User Data', 'sdk_storage', 'log');
const INBOX = process.env.TASKBARPULSE_INBOX || path.join(LOCAL, 'TaskbarPulse', 'inbox');
const STATE_FILE = path.join(LOCAL, 'TaskbarPulse', 'doubao-bridge-state.json');
const LOG_FILE = path.join(LOCAL, 'TaskbarPulse', 'logs', 'doubao-bridge.log');
const POLL_MS = Number(process.env.DOUBAO_POLL_MS || 2000);
const BACKFILL_BYTES = Number(process.env.DOUBAO_STARTUP_BACKFILL_BYTES || 40000); // 首见只回看最近40KB
const SOURCE_ID = 'doubao';
const SOURCE_LABEL = '豆包';
const PROCESS_NAME = 'Doubao';

function log(msg) {
  const line = `${new Date().toISOString()} ${msg}\n`;
  try { fs.appendFileSync(LOG_FILE, line); } catch (_) { /* ignore */ }
}

function loadState() {
  try { return JSON.parse(fs.readFileSync(STATE_FILE, 'utf8')); } catch (_) { return {}; }
}
function saveState(s) {
  try {
    const t = STATE_FILE + '.tmp';
    fs.writeFileSync(t, JSON.stringify(s));
    fs.renameSync(t, STATE_FILE);
  } catch (e) { log(`state save failed: ${e.message}`); }
}

// 找当天（文件名日期前缀 yyyy.MMDD）最新的 saman_frontend_*.log
function currentLogFile() {
  let files;
  try { files = fs.readdirSync(LOG_DIR); } catch (_) { return null; }
  const now = new Date();
  const prefix = `saman_frontend_${now.getFullYear()}.${String(now.getMonth() + 1).padStart(2, '0')}${String(now.getDate()).padStart(2, '0')}.`;
  const todays = files.filter((f) => f.startsWith(prefix)).sort();
  if (todays.length) return path.join(LOG_DIR, todays[todays.length - 1]);
  // 跨天还没新文件时退回全局最新
  const all = files.filter((f) => /^saman_frontend_\d{4}\.\d{4}\.\d+\.log$/.test(f)).sort();
  return all.length ? path.join(LOG_DIR, all[all.length - 1]) : null;
}

function publish(evt) {
  fs.mkdirSync(INBOX, { recursive: true });
  const name = `evt-doubao-${Date.now()}-${Math.random().toString(36).slice(2, 8)}.json`;
  const tmp = path.join(INBOX, name + '.tmp');
  fs.writeFileSync(tmp, JSON.stringify({ producer: 'doubao-bridge', events: [evt] }));
  fs.renameSync(tmp, path.join(INBOX, name));
  log(`published conv=${evt.sessionId} title="${evt.title}"`);
}

// 从 chunk 文本里抽取所有 reply-end 事件。真实格式（已核对）：
//   ...logifier-report]: {"version":1,"type":"event",...,"eventName":"on_message_receiving_update","meta":{"event_summary":"SSE_REPLY_END:1,...","reply_end_type":1,"report_trigger":"reply_end","session_id":"..."}}
//   紧随其后约 60 字符处有字面量块 "message":"\nSSE_REPLY_END:\n\nend_type: 1,\n\nmsg_id: <id>,..."
//   conversation_id 出现在 ±3KB 窗口内
function parseEnds(text) {
  const out = [];
  const seen = new Set();
  const re = /"eventName":"on_message_receiving_update"[^"]*"meta":\{([^}]*?"session_id":"[^"]+"[^}]*?)\}/g;
  let m;
  while ((m = re.exec(text))) {
    const meta = m[1];
    if (!/SSE_REPLY_END/.test(meta)) continue;
    const sid = (meta.match(/"session_id":"([^"]+)"/) || [])[1] || '';
    const et = Number((meta.match(/"reply_end_type":(\d+)/) || [])[1] || 0);
    // 附近的字面量块给出 msg_id
    const after = text.slice(m.index, m.index + 700);
    const lit = after.match(/end_type:\s*\d+,\\n\\nmsg_id:\s*(\d+)/);
    const msgId = lit ? lit[1] : '';
    // 附近窗口里的会话号
    const win = text.slice(Math.max(0, m.index - 3000), m.index + 3000);
    const convs = [...win.matchAll(/"conversation_id":"?(\d+)"?/g)].map((x) => x[1]);
    const key = `u|${sid}`; // 同一 session_id 的 end_type 1/2/3 是同一轮回复的分阶段上报，只发一条
    if (seen.has(key)) continue;
    seen.add(key);
    out.push({ sessionId: sid, endType: et, msgId, conversationId: convs.length ? convs[convs.length - 1] : '' });
  }
  return out;
}

function nearestConversationId(text, idx) {
  const before = text.slice(Math.max(0, idx - 4000), idx);
  const m = [...before.matchAll(/"conversation_id":"?(\d+)"?/g)];
  if (m.length) return m[m.length - 1][1];
  const after = text.slice(idx, idx + 4000);
  const m2 = after.match(/"conversation_id":"?(\d+)"?/);
  return m2 ? m2[1] : '';
}

function tick() {
  const file = currentLogFile();
  if (!file) return;
  const state = loadState();
  const st = state[file];
  let offset;
  if (st && st.offset != null && st.ino === (fs.statSync(file).ino || 0)) {
    offset = st.offset;
  } else {
    const size = fs.statSync(file).size;
    offset = Math.max(0, size - BACKFILL_BYTES); // 新文件/换 inode：基线化到尾部附近
    state[file] = { ino: fs.statSync(file).ino || 0, offset };
    saveState(state);
    log(`baseline ${path.basename(file)} at ${offset}/${size}`);
    return;
  }
  let fh;
  try {
    fh = fs.openSync(file, 'r');
    const size = fs.fstatSync(fh).size;
    if (size < offset) { state[file].offset = 0; saveState(state); return; } // 截断/轮转
    if (size === offset) return;
    const len = Math.min(size - offset, 1 << 20);
    const buf = Buffer.alloc(len);
    fs.readSync(fh, buf, 0, len, offset);
    state[file].offset = offset + len;
    saveState(state);
    const text = buf.toString('utf8');
    for (const ev of parseEnds(text)) {
      const dedupe = `u:${ev.sessionId}`; // 不按 endType 分键：1/2/3 同轮重复上报曾造成三连发
      const dkey = `done:${dedupe}`;
      if (state[dkey]) continue;
      state[dkey] = Date.now();
      publish({
        source: SOURCE_ID,
        sourceLabel: SOURCE_LABEL,
        title: '豆包对话',
        summary: '回复已完成',
        status: 'success',
        sessionId: ev.conversationId || ev.msgId || ev.sessionId || undefined,
        processName: PROCESS_NAME,
        timestamp: new Date().toISOString(),
      });
      // 清理旧的 done 键，防状态无限膨胀
      const nowMs = Date.now();
      for (const k of Object.keys(state)) {
        if (k.startsWith('done:') && nowMs - state[k] > 24 * 3600 * 1000) delete state[k];
      }
      saveState(state);
    }
  } catch (e) {
    log(`read error: ${e.message}`);
  } finally {
    if (fh !== undefined) { try { fs.closeSync(fh); } catch (_) { /* noop */ } }
  }
}

log(`doubao-bridge started; logDir=${LOG_DIR}; inbox=${INBOX}`);
tick();
setInterval(() => { try { tick(); } catch (e) { log(`tick error: ${e.message}`); } }, POLL_MS);
