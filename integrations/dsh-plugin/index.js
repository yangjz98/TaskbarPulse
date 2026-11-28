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
 */
import fs from 'node:fs'
import os from 'node:os'
import path from 'node:path'

export const name = 'taskbarpulse-notify'

/** 依赖的 Host 服务；缺任何一个插件就不激活，而不是抛错。 */
export const inject = ['agents', 'sessionTitle']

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
    // 指向这一轮具体对话的深链接。点通知时优先打开它 ——
    // 只切 dsh 主窗口是定位不到「是哪一条对话」的，用户还得自己翻侧栏。
    link: deepLinkFor(info.sessionId, options),
    processName: 'DeepSeek Harness',
    workingDirectory: info.workingDirectory,
    timestamp: new Date().toISOString(),
  }
}

/**
 * 生成 dsh 会话的深链接。
 *
 * 优先用调用方在 config 里给的模板（`sessionLinkTemplate`，
 * 支持 `{sessionId}` 占位符），这样可以适配将来 URL 方案变化。
 * 没配就用默认的 `dsh://session/<id>` —— dsh 桌面端注册了 `dsh` scheme。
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

export function apply(ctx, rawConfig) {
  const options = readOptions(rawConfig)
  if (!options.enabled) return
  const inbox = options.inboxDirectory

  /** 会话级标题缓存，避免每轮都去折叠 log。 */
  const titles = new WeakMap()
  /** 子代理的收尾不该弹通知，记下来跳过。 */
  const skipped = new WeakSet()

  ctx.on('agent/created', ({ agent }) => {
    try {
      const header = agent?.session?.header
      const origin = header?.origin ?? header?.meta?.origin
      if (origin === 'subagent') skipped.add(agent.session)
    } catch {
      /* 拿不到 header 就当作主会话处理 */
    }
  })

  ctx.on('session/event', (session, event) => {
    if (event.type === 'session/title') {
      titles.set(session, event.data?.title)
      return
    }
    if (event.type !== 'turn/end') return
    if (skipped.has(session)) return

    const status = statusOf(event.data?.reason)
    if (status === 'cancelled' && !options.notifyOnCancel) return

    let title = titles.get(session)
    if (!title) {
      try {
        title = ctx.sessionTitle.get(session)?.title
      } catch {
        /* 标题服务未就绪时回退到默认标题 */
      }
      if (title) titles.set(session, title)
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
    } catch (error) {
      ctx.logger?.warn?.(`TaskbarPulse 通知投递失败：${String(error)}`)
    }
  })
}
