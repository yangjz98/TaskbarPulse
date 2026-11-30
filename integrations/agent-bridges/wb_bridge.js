/**
 * wb_bridge.js — WorkBuddy → TaskbarPulse 完成通知桥（独立常驻进程）
 *
 * WorkBuddy（腾讯 CodeBuddy 系桌面端）把每轮对话完整落在：
 *   %USERPROFILE%\.workbuddy\projects\<项目>\ <sessionId>.jsonl
 * 但没有对外通知机制。本脚本尾随这些 jsonl：每当某会话出现一条新的
 * 「assistant message 且 status=completed」，并且该文件静默 settleMs
 * 毫秒（说明这一轮真的说完了、不是中间步骤），就向 TaskbarPulse 的
 * inbox 投递一条 source=workbuddy 的事件。
 *
 * 事件格式与 TaskbarPulse docs/agent-events.md 一致；先写 .tmp 再改名。
 * 状态持久化在 %LOCALAPPDATA%\TaskbarPulse\wb-bridge-state.json，
 * 重启后不会把旧会话重新弹一遍。
 *
 * 用法：node wb_bridge.js            （前台跑，Ctrl+C 退出）
 *       注册为开机自启见 install 注释底部。
 */
const fs = require('fs')
const os = require('os')
const path = require('path')

// 监视目录：默认 ~/.workbuddy/projects；可用环境变量 WB_BRIDGE_DIRS 追加
// 额外目录（分号分隔，便于自测），如 WB_BRIDGE_DIRS=C:\tmp\fakeproj
const WB_DEFAULT = path.join(os.homedir(), '.workbuddy', 'projects')
function watchDirs() {
  const dirs = [WB_DEFAULT]
  for (const d of String(process.env.WB_BRIDGE_DIRS || '').split(';')) {
    if (d.trim()) dirs.push(d.trim())
  }
  return dirs
}
const INBOX = path.join(process.env.LOCALAPPDATA || os.tmpdir(), 'TaskbarPulse', 'inbox')
const STATE_FILE = path.join(process.env.LOCALAPPDATA || os.tmpdir(), 'TaskbarPulse', 'wb-bridge-state.json')
const LOG_FILE = path.join(process.env.LOCALAPPDATA || os.tmpdir(), 'TaskbarPulse', 'logs', 'wb-bridge.log')

const POLL_MS = 3000        // 扫目录间隔
const SETTLE_MS = 6000      // 文件静默这么久才认为本轮结束（避免弹中间步骤）
const STARTUP_BACKFILL_MS = 120000 // 启动时只补最近 2 分钟内真正结束的轮次
const SUMMARY_LEN = 140

let logOn = true
function log(msg) {
  if (!logOn) return
  try {
    fs.mkdirSync(path.dirname(LOG_FILE), { recursive: true })
    fs.appendFileSync(LOG_FILE, `${new Date().toISOString()} ${msg}\n`, 'utf8')
  } catch {}
}

// ── 状态：sessionId -> { file, lastMsgId, mtimeMs } ──────────────────
let state = {}
try { state = JSON.parse(fs.readFileSync(STATE_FILE, 'utf8')) } catch { state = {} }
let stateDirty = false
function saveState() {
  if (!stateDirty) return
  const tmp = `${STATE_FILE}.tmp`
  fs.writeFileSync(tmp, JSON.stringify(state), 'utf8')
  fs.renameSync(tmp, STATE_FILE)
  stateDirty = false
}

// ── 解析一个 jsonl 尾部，找最后一条完成的 assistant 消息 + 标题 ──────
function inspectFile(file) {
  let text
  try { text = fs.readFileSync(file, 'utf8') } catch { return null }
  const lines = text.split('\n')
  let aiTitle = ''
  let cwd = ''
  let sessionId = ''
  let last = null
  for (const l of lines) {
    if (!l.trim()) continue
    let o
    try { o = JSON.parse(l) } catch { continue }
    if (!sessionId && o.sessionId) sessionId = o.sessionId
    if (!cwd && o.cwd) cwd = o.cwd
    if (o.type === 'ai-title' && o.aiTitle) aiTitle = o.aiTitle
    if (o.type === 'session-meta' && !aiTitle) {
      const t = o.meta && o.meta['codebuddy.ai/sessionTitle']
      if (Array.isArray(t) && t[0] && t[0].aiTitle) aiTitle = t[0].aiTitle
    }
    if (o.type === 'message' && o.role === 'assistant' && o.status === 'completed') last = o
  }
  if (!last) return null
  let summary = ''
  for (const c of last.content || []) {
    if ((c.type === 'output_text' || c.type === 'text') && c.text) summary += (summary ? '\n' : '') + c.text
  }
  summary = summary.replace(/\s+/g, ' ').trim().slice(0, SUMMARY_LEN)
  return {
    msgId: String(last.id || ''),
    ts: Number(last.timestamp) || 0,
    title: aiTitle || 'WorkBuddy 对话',
    summary: summary || '本轮已完成',
    sessionId: sessionId || path.basename(file, '.jsonl'),
    cwd,
  }
}

function publish(info) {
  const stamp = new Date().toISOString().replace(/[:.]/g, '-')
  const file = path.join(INBOX, `evt-workbuddy-${stamp}-${Math.random().toString(36).slice(2, 8)}.json`)
  const payload = {
    producer: 'wb-bridge',
    events: [{
      source: 'workbuddy',
      sourceLabel: 'WorkBuddy',
      title: info.title,
      summary: info.summary,
      status: 'success',
      sessionId: info.sessionId,
      processName: 'WorkBuddy',
      workingDirectory: info.cwd || '',
      timestamp: new Date().toISOString(),
    }],
  }
  try {
    fs.mkdirSync(INBOX, { recursive: true })
    const tmp = `${file}.tmp`
    fs.writeFileSync(tmp, JSON.stringify(payload), 'utf8')
    fs.renameSync(tmp, file)
    log(`published session=${info.sessionId} title=${JSON.stringify(info.title)} -> ${path.basename(file)}`)
  } catch (e) {
    log(`publish FAILED session=${info.sessionId}: ${String(e)}`)
  }
}

function listJsonl() {
  const out = []
  for (const root of watchDirs()) {
    let projects
    try { projects = fs.readdirSync(root) } catch { continue }
    for (const p of projects) {
      const pd = path.join(root, p)
      let st
      try { st = fs.statSync(pd) } catch { continue }
      if (!st.isDirectory()) continue
      let files
      try { files = fs.readdirSync(pd) } catch { continue }
      for (const f of files) if (f.endsWith('.jsonl')) out.push(path.join(pd, f))
    }
  }
  return out
}

function tick() {
  const now = Date.now()
  for (const file of listJsonl()) {
    let mtimeMs
    try { mtimeMs = fs.statSync(file).mtimeMs } catch { continue }
    const sid = path.basename(file, '.jsonl')
    const prev = state[sid]
    // 文件还在被写（未静默）→ 下一轮再看
    if (now - mtimeMs < SETTLE_MS) continue
    const info = inspectFile(file)
    if (!info) continue
    if (prev && prev.lastMsgId === info.msgId) continue // 这条已经处理过
    const firstSeen = !prev
    // 首次见到该文件：只有「这轮刚刚结束」才补发，历史会话静默跳过
    if (firstSeen && now - info.ts > STARTUP_BACKFILL_MS) {
      state[sid] = { file, lastMsgId: info.msgId, mtimeMs }
      stateDirty = true
      continue
    }
    state[sid] = { file, lastMsgId: info.msgId, mtimeMs }
    stateDirty = true
    publish(info)
  }
  saveState()
}

log(`wb-bridge started; watching ${watchDirs().join(' | ')}; inbox=${INBOX}`)
setInterval(tick, POLL_MS)
tick()
process.on('SIGINT', () => { saveState(); process.exit(0) })
process.on('SIGTERM', () => { saveState(); process.exit(0) })

/* 开机自启安装（一次性，管理员不需要）：
   $node="C:\Users\yangj\.workbuddy\binaries\node\versions\22.22.2-6\node.exe"
   $wsh=New-Object -ComObject WScript.Shell
   $lnk=$wsh.CreateShortcut("$([Environment]::GetFolderPath('Startup'))\WorkBuddy-TaskbarPulse.lnk")
   $lnk.TargetPath=$node; $lnk.Arguments='"...wb_bridge.js"'; $lnk.WindowStyle=7; $lnk.Save()
   （或用 schtasks /create /tn WorkBuddyNotifyBridge /tr "..." /sc onlogon）
*/
