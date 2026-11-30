/**
 * TaskbarPulse ← DSH 助手完成通知（Host 半）。
 *
 * 监听每一轮对话的收尾事件 `turn/end`，把「哪个会话、什么标题、成功还是失败」
 * 写成一个 json 投递到 TaskbarPulse 的收件箱目录：
 *
 *   %LOCALAPPDATA%\TaskbarPulse\inbox\evt-*.json
 *
 * TaskbarPulse 每秒扫一次这个目录，弹任务栏气泡并点亮面板上的 AI 角标；
 * 点气泡会激活 DeepSeek Harness 窗口，回到那次对话。
 *
 * 为什么用「文件投递」而不是命名管道 / 本地 socket：
 *   - 任何语言、任何程序都能写一个 json；
 *   - TaskbarPulse 没启动时也不会报错，文件会等它启动后被消费；
 *   - 出问题能直接看文件，最容易排查。
 *
 * 为什么**不导出 Config**：本地 bundle 用 `link:` 装进来时没有自己的
 * node_modules，`import z from '@deepseek-ai/schemastery'` 会直接
 * ERR_MODULE_NOT_FOUND；而 Cordis 只要看到 `Config` 就会调
 * `Config.validate(config)`，写成手写对象则报 `reading 'validate'`。
 * 所以这里不声明 Config，改为读环境变量（见下方 `readOptions`）。
 *
 * ── v0.4.1 修正（2026-11-30）──────────────────────────────────────────
 * v0.4.0 监听的是 `ctx.on('session/event', (session, event) => …)`，但
 * dsh-session 的 `commit()` 并不走 `ctx.emit`：它用
 * `ctx.events.dispatch('emit', [carrier, 'session/event', session, event])`
 * 先收集回调、再逐个直调，而 carrier 是 `scopeTarget(session)` 的**作用域
 * 载体**——按设计，作用域标签在 `ctx.on(...)` 里注册的监听器（未打标）本来
 * 就该收到，但实测这条路径在 DSH 桌面端一次也没投递成功。真正稳定的挂载点
 * 是持久化服务自己用的那条：
 *
 *   ctx.inject(['sessions'], (c) => c.sessions.store 里的会话)
 *   + `ctx.on('session/flush', (session) => …)`  ← SessionStore.flush() 的
 *     契约原话：「Persistence is a plugin concern (subscribe to
 *     session/event, drain on session/flush)」。
 *
 * 所以这里改成**双保险**：
 *   1. 主路径：订阅 `session/flush`（每轮请求结束都会触发一次耐久检查点），
 *      对比该会话 log 的最后一条 `turn/end` 与已投递过的 seq，只投递新的；
 *   2. 兜底：每 `pollIntervalMs` 毫秒扫一遍 `ctx.sessions.list()`，同样按
 *      seq 去重。即使某条 flush 被别的插件吞掉也不会漏通知。
 *
 * 每次投递都会在 `logTarget()` 指向的文件里追加一行，`--diag` 或用户
 * 发现「没弹通知」时可直接看到是「插件没跑」还是「TaskbarPulse 没收到」。
 *
 * ── v0.4.2 修正（2026-11-30）──────────────────────────────────────────
 * cordis 的 `events.dispatch('emit', [carrier, 'session/flush', session])`
 * 是**从发起的 ctx 向上**收集已经注册的监听器；`SessionStore.flush()` 用的是
 * store 自己那条注入过的 ctx（等于 sessions 服务的 fiber）。v0.4.1 没把
 * `sessions` 放进 inject，插件 fiber 一旦跑在 store 下面，`session/flush`
 * 就永远收不到（上一版漏通知的真实原因）。现在 inject 里带上 `sessions`，
 * 保证插件 fiber 一定在 store 的监听范围内。
 */
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'

export const name = 'taskbarpulse-notify'

/**
 * 依赖的 Host 服务；缺任何一个插件就不激活，而不是抛错。
 *
 * - `sessions` 由 `@deepseek-ai/dsh-session` 的 `SessionStore` 提供（服务名 `sessions`），
 *   提供 `list()` / `get(id)` / `flush(session)`；
 * - `sessionTitle` 由 `@deepseek-ai/dsh-session-title` 提供，`SessionTitleService.get(session)`
 *   返回最新的折叠标题；
 * - `agents` 由 `@deepseek-ai/dsh-agent-loop` 提供（`AgentLoop` 自己就 inject 了
 *   `["agents","sessions","llm","tools","systemPrompt","sessionProjections"]`），
 *   它发布 `agent/created` / `agent/disposed`，用来把子代理（workflow 里的每个成员
 *   都是一条独立会话）排除掉，避免一轮 workflow 弹十几条通知。
 */
export const inject = ['agents', 'sessions', 'sessionTitle']

/** 从环境变量读配置，全部可选，缺省即全开。 */
function readOptions(config) {
  const raw = config && typeof config === 'object' ? config : {}
  const env = process.env
  return {
    enabled: raw.enabled !== false && env.TASKBARPULSE_NOTIFY !== '0',
    notifyOnCancel: raw.notifyOnCancel !== false,
    titleFallback:
      typeof raw.titleFallback === 'string' && raw.titleFallback
        ? raw.titleFallback
        : 'DSH 对话',
    // 深链接模板，支持 {sessionId} 占位符；留空则用 dsh://session/<id>。
    sessionLinkTemplate:
      typeof raw.sessionLinkTemplate === 'string' ? raw.sessionLinkTemplate : '',
    // 留空则用 %LOCALAPPDATA%\TaskbarPulse\inbox。
    inboxDirectory:
      (typeof raw.inboxDirectory === 'string' && raw.inboxDirectory) ||
      env.TASKBARPULSE_INBOX ||
      path.join(env.LOCALAPPDATA ?? os.tmpdir(), 'TaskbarPulse', 'inbox'),
    // 兜底轮询间隔；0 = 只用 session/flush。
    pollIntervalMs: Number.isFinite(raw.pollIntervalMs) ? Math.max(0, raw.pollIntervalMs) : 5000,
    // 投递日志（追加写）；留空则用 <inbox>\..\logs\plugin-notify.log。
    logFile: typeof raw.logFile === 'string' ? raw.logFile : '',
  }
}

/** 插件自己的投递日志路径。 */
function logTarget(options) {
  if (options.logFile) return options.logFile
  return path.join(path.dirname(options.inboxDirectory), 'logs', 'plugin-notify.log')
}

/** 追加一行日志，永不抛错（日志失败不该影响对话）。 */
function log(logFile, message) {
  try {
    fs.mkdirSync(path.dirname(logFile), { recursive: true })
    fs.appendFileSync(logFile, `${new Date().toISOString()} ${message}\n`, 'utf8')
  } catch {
    /* 日志写不了就算了 */
  }
}

/** 每次投递的文件格式，与 TaskbarPulse 的 AgentEvents.cs 一一对应。 */
function toWireEvent(info, options) {
  return {
    source: 'dsh',
    sourceLabel: 'DSH',
    title: info.title,
    summary: info.summary,
    status: info.status,
    sessionId: info.sessionId,
    // 指向这一轮具体对话的深链接。点通知时优先打开它。
    link: deepLinkFor(info.sessionId, options),
    processName: 'DeepSeek Harness',
    workingDirectory: info.workingDirectory,
    timestamp: new Date().toISOString(),
  }
}

/**
 * 生成 dsh 会话的深链接。
 *
 * 注意 options 必须由调用方传进来：`apply()` 里的 `options` 是函数局部变量，
 * 直接引用会抛 ReferenceError（被 catch 吞掉后 link 永远是空串）。
 */
function deepLinkFor(sessionId, options) {
  const id = String(sessionId ?? '').trim()
  if (!id) {
    return ''
  }

  const template = options?.sessionLinkTemplate
  if (typeof template === 'string' && template) {
    return template.replaceAll('{sessionId}', encodeURIComponent(id))
  }

  return `dsh://session/${encodeURIComponent(id)}`
}

/** `turn/end` 的 reason.kind → TaskbarPulse 认识的三种状态。 */
function statusOf(reason) {
  switch (reason?.kind) {
    case 'completed':
      return 'success'
    case 'aborted':
    case 'interrupted':
    case 'forked':
      return 'cancelled'
    default:
      return 'error'
  }
}

/** 一句话说明这轮为什么结束，显示在气泡副标题里。 */
function summaryOf(reason) {
  const kind = reason?.kind ?? 'completed'
  if (kind === 'completed') return '本轮已完成'
  if (kind === 'aborted') return '已中止'
  if (kind === 'interrupted') return '被中断'
  if (kind === 'blocked') return '被阻止'
  if (kind === 'max-tokens') return '达到输出上限'
  if (kind === 'error') {
    const message = reason?.error?.message
    return typeof message === 'string' && message ? message.slice(0, 120) : '执行失败'
  }
  return kind
}

/** 从会话 log 里倒着找最后一条 `turn/end`（log 可能很长，最多回看 400 条）。 */
function lastTurnEnd(session) {
  const log = session?.log
  if (!log || typeof log.length !== 'number') return undefined
  const from = Math.max(0, log.length - 400)
  for (let index = log.length - 1; index >= from; index -= 1) {
    const event = log[index]
    if (event?.type === 'turn/end') return event
  }
  return undefined
}

export function apply(ctx, rawConfig) {
  const options = readOptions(rawConfig)
  if (!options.enabled) return
  const inbox = options.inboxDirectory
  const logFile = logTarget(options)

  /** session → 已投递过的最后 turn/end seq，用来去重。 */
  const delivered = new WeakMap()

  log(logFile, `plugin loaded; inbox=${inbox}`)

  /** 把一条 turn/end 投递到收件箱。 */
  function publish(session, event) {
    const status = statusOf(event.data?.reason)
    if (status === 'cancelled' && !options.notifyOnCancel) return

    let title = ''
    try {
      title = ctx.sessionTitle.get(session)?.title ?? ''
    } catch {
      /* 标题服务未就绪时回退到默认标题 */
    }

    const header = session.header
    const info = {
      title: title || options.titleFallback,
      summary: summaryOf(event.data?.reason),
      status,
      sessionId: String(session.id ?? ''),
      workingDirectory: header?.cwd ?? header?.meta?.cwd ?? '',
    }

    try {
      fs.mkdirSync(inbox, { recursive: true })
      const stamp = new Date().toISOString().replace(/[:.]/g, '-')
      const file = path.join(inbox, `evt-dsh-${stamp}-${Math.random().toString(36).slice(2, 8)}.json`)
      // 先写临时文件再改名：TaskbarPulse 不会读到写了一半的 json。
      const temp = `${file}.tmp`
      fs.writeFileSync(temp, JSON.stringify({ producer: 'dsh', events: [toWireEvent(info, options)] }), 'utf8')
      fs.renameSync(temp, file)
      log(logFile, `published seq=${event.seq} session=${info.sessionId} status=${status} title=${JSON.stringify(info.title)} -> ${path.basename(file)}`)
    } catch (error) {
      log(logFile, `publish FAILED seq=${event.seq} session=${String(session?.id)}: ${String(error)}`)
    }
  }

  /** 扫描一个会话，投递比上次更新的 turn/end。 */
  function drain(session, why) {
    try {
      if (!session || typeof session !== 'object') return
      const event = lastTurnEnd(session)
      if (!event) return
      if (delivered.get(session) === event.seq) return
      delivered.set(session, event.seq)
      publish(session, event)
    } catch (error) {
      log(logFile, `drain FAILED (${why}): ${String(error)}`)
    }
  }

  // ── 主路径：耐久检查点。SessionStore.flush() 每轮结束都会调到这里。
  ctx.on('session/flush', (session) => {
    drain(session, 'session/flush')
  })

  // ── 兜底：定时扫描所有活会话（flush 被吞 / 分支会话漏掉时仍能补上）。
  if (options.pollIntervalMs > 0) {
    const timer = setInterval(() => {
      try {
        for (const session of ctx.sessions?.list?.() ?? []) drain(session, 'poll')
      } catch (error) {
        log(logFile, `poll FAILED: ${String(error)}`)
      }
    }, options.pollIntervalMs)
    // 让 DSH 能干净退出；Node 在 Cordis 里也可能没有 unref。
    timer?.unref?.()
    ctx.effect?.(() => () => clearInterval(timer), 'taskbarpulse-notify.poll')
  }

  // ── 启动时先把「已经结束但没通知过」的会话补一遍（插件热装/重启场景）。
  try {
    for (const session of ctx.sessions?.list?.() ?? []) drain(session, 'startup')
  } catch {
    /* 忽略 */
  }
}
