# TaskbarPulse 完成通知（DSH 插件）

把 DeepSeek Harness 每一轮对话的收尾结果，投递到 **TaskbarPulse** 任务栏面板的
「AI 助手通知」收件箱，任务栏会弹气泡、面板亮起角标；点一下气泡就回到那次对话。

没有这个插件时，DSH 没有任何东西去写收件箱——面板本身只负责**显示**，
所以会出现「任务跑完了但没通知」。

## 它做什么

- 监听 `turn/end`：`completed → success`，`aborted / interrupted / forked → cancelled`，其余 → `error`；
- 子代理的收尾**不通知**，只有主会话结束才弹；
- 标题取 `session/title`，取不到退回 `sessionTitle` 服务，再退回「DSH 对话」；
- 投递方式是写文件：`%LOCALAPPDATA%\TaskbarPulse\inbox\evt-dsh-*.json`
  （先写 `.tmp` 再改名，TaskbarPulse 不会读到写了一半的文件）。

## 链路

```
DSH turn/end ──写 json──> %LOCALAPPDATA%\TaskbarPulse\inbox\
                              │  每秒轮询 + FileSystemWatcher
                              ▼
                       TaskbarPulse 面板 → 角标 / 气泡
                              │  点气泡
                              ▼
                       127.0.0.1:17891 导航桥 ──> client.js 轮询 ──> uiWorkspace.openSession(sessionId)
```

`client.js` 是渲染层那半截：它每 700ms 取一次待跳转的 sessionId，
所以「点通知回到那条具体对话」也依赖本插件。

## 配置

改 `cordis.patch.yml` 的 `config`，或设环境变量：

| 键 | 环境变量 | 默认 | 说明 |
| --- | --- | --- | --- |
| `enabled` | `TASKBARPULSE_NOTIFY=0` 关闭 | 开 | 总开关 |
| `notifyOnCancel` | — | 开 | 中止 / 中断是否也通知 |
| `titleFallback` | — | `DSH 对话` | 拿不到标题时的兜底 |
| `inboxDirectory` | `TASKBARPULSE_INBOX` | `%LOCALAPPDATA%\TaskbarPulse\inbox` | 自定义收件箱 |

TaskbarPulse 侧的来源白名单在 `%APPDATA%\TaskbarPulse\settings.json` 的
`agents.sources`，本插件写入的 `source` 是 `dsh`，必须留在白名单里。
**改完白名单要重启 TaskbarPulse**——它只在启动时读一次 settings.json。

## WorkBuddy 通知桥（wb_bridge.js）

WorkBuddy 不是 DSH 会话，走的是独立的旁路桥（不依赖本插件进程）：

```
~/.workbuddy/projects/*/*.jsonl ──每3s轮询──> wb_bridge.js ──写 json──> inbox\evt-workbuddy-*.json
```

- 部署位置：`%LOCALAPPDATA%\TaskbarPulse\wb_bridge.js`；
- 判定「完成」：会话文件停止写入 6s 后，最后一条 assistant `status:"completed"` 消息即收尾回复；
  标题取 `ai-title` / session-meta 的 aiTitle，摘要取该回复正文前 140 字；
- 去重状态：`%LOCALAPPDATA%\TaskbarPulse\wb-bridge-state.json`（按 sessionId 记已发的消息 id）；
  首次见到的旧会话若收尾时间超过 2 分钟则静默跳过，不会开机轰炸；
- 日志：`%LOCALAPPDATA%\TaskbarPulse\logs\wb-bridge.log`；
- 常驻方式：见下面「看门狗」一节；
- 测试钩子：环境变量 `WB_BRIDGE_DIRS`（`;` 分隔）可追加监视目录。

## ChatGPT 通知桥（gpt_bridge.js）

ChatGPT 桌面版（MSIX `OpenAI.Codex`）本地就是 Codex 内核，会话轮次全部落盘在
`~/.codex`，桥每 4s 查一次（复制 db+wal 到临时目录再读，不与写者争锁）：

```
~/.codex/thread_history_1.sqlite (thread_turns/thread_items)
        + state_5.sqlite (threads.title)
        + logs_2.sqlite WAL 里的 "app-server event: turn/completed"（chat 模式）
   ──sqlite3 CLI──> gpt_bridge.js ──写 json──> inbox\evt-gpt-*.json
```

- 判定「完成」：`thread_turns.status ∈ {completed, failed, interrupted}` 出现新行；
  标题取会话 title，摘要取 `final_agent_item_id` 指向的回复正文前 140 字；
- 状态文件 `%LOCALAPPDATA%\TaskbarPulse\gpt-bridge-state.json`，旧轮次静默基线化；
- **chat 模式（chatgpt.com 普通聊天）**：消息本体在服务器端、本地没有正文；
  但 Codex app-server 会把每轮结束记进 `logs_2.sqlite` 的 WAL——桥把 db+wal
  在内存合并成快照后扫 `turn/completed` 行，发「ChatGPT 对话 · 回复已完成」
  （无正文属系统限制；thread_id 从附近 session_loop 行回填，用于点通知切窗口）；
- sqlite3 用 anaconda 自带的（`SQLITE3_PATH` 环境变量可覆盖）。

## 豆包通知桥（doubao_bridge.js）

豆包桌面版回复正文不落地（protobuf + 加密 sqlite），但前端遥测是明文日志：

```
%LOCALAPPDATA%\Doubao\User Data\sdk_storage\log\saman_frontend_<date>.log
   ──按字节偏移 tail，2s 轮询──> doubao_bridge.js ──写 json──> inbox\evt-doubao-*.json
```

- 判定「完成」：`on_message_receiving_update` 且 `event_summary` 含 `SSE_REPLY_END`
  的行（end_type 1/2/3 都算一轮结束），±3KB 窗口内取 `conversation_id`；
- 首见文件只回看尾部 40KB，历史轮次不会轰炸；
- 限制：只能通知「豆包回复完成」，没有标题和摘要正文；若字节跳动哪天关掉
  logifier 遥测，信号会静默消失（届时可退化为 IndexedDB WAL 增长的低置信信号）；
- 状态文件 `doubao-bridge-state.json`，日志 `doubao-bridge.log`。

## 看门狗与开机自启

三个桥由一个纯 node 监管进程 `bridges_supervisor.js` 统一带起（任一桥退出 5s 后
重启；实测 kill 子进程能自动复活）。不要用 cmd 包装——本机沙箱环境下
`start` 派生的孙进程会被作业对象回收，cmd 循环整棵死掉；node `child_process.spawn`
不受影响。拉起链：

```
「启动」\WorkBuddy-TaskbarPulse桥.lnk → bridge\start-wb-bridge.vbs（隐藏窗口）
    → %NODE% bridges_supervisor.js → wb / gpt / doubao 三个桥
```

监管日志：`logs\bridges-supervisor.log`。

## 事件协议

完整协议见 TaskbarPulse 仓库的 `docs/agent-events.md`；本插件的 `index.js` 头注释里
也写了为什么用文件投递、为什么不导出 Config schema。

## 其它来源（claude / cursor / gemini / trae / opencode）

白名单已全部放开，但**通知需要有东西往 inbox 写**。目前的生产者：`dsh`（本插件）、
`workbuddy`、`chatgpt`、`doubao`（上面三个桥）。其余应用等出现可读取的本地会话产物后，
照上面的模式各写一个小桥即可；opencode 类 CLI 也可以直接在脚本结束时手动写一条 inbox json。

## 安装

在 DSH 里：**插件** → 添加插件 → 选择本目录；或

```
plugin_manager action=install_bundle target=<本目录绝对路径>
```
