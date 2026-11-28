# AI 助手完成通知：事件协议

TaskbarPulse 的面板上有一个 **AI 角标**。任何程序只要往「收件箱」里写一条 json，
角标就会亮起、任务栏下方弹出气泡，点一下就能回到那个对话 / 那个窗口。

## 为什么用文件而不是管道

- **谁都能写**：PowerShell、Python、Node、Go、C# 都只是写个文件，不需要 SDK。
- **不要求 TaskbarPulse 常驻**：助手写完就退出，文件会等 TaskbarPulse 启动后再消费。
- **不会卡住生产者**：没有「对方没监听」这种错误。
- **可调试**：出事时文件还躺在目录里，打开就能看。

## 收件箱位置

```
%LOCALAPPDATA%\TaskbarPulse\inbox\*.json
```

- 每秒轮询 + `FileSystemWatcher` 双保险；
- **读到即删**（完成通知是一次性的）；
- 建议「先写 `.tmp` 再改名成 `.json`」，TaskbarPulse 就不会读到写了一半的文件。

## 文件格式

```jsonc
{
  "producer": "dsh",          // 可省略，仅用于日志
  "events": [                 // 也可以直接写一个数组，或只写一个事件对象
    {
      "source": "dsh",                   // 来源标识：dsh / chatgpt / doubao / 自定义
      "sourceLabel": "DSH",              // 气泡上显示的来源名
      "title": "任务栏媒体面板",          // 会话标题或任务名
      "summary": "本轮已完成",            // 一句话说明（可空）
      "status": "success",               // success / error / cancelled
      "sessionId": "abc123",             // 会话 ID（可空）
      "link": "",                        // 可点击打开的链接（可空）
      "processName": "DeepSeek Harness", // 点击时优先切到这个进程的窗口（可空）
      "workingDirectory": "D:\\Work",   // 点击时兜底打开这个目录（可空）
      "timestamp": "2026-11-28T05:32:39.081Z"
    }
  ]
}
```

### 点击后的定位顺序

1. `processName` 对应进程有主窗口 → 还原并切到前台；
2. `link` 非空 → 用默认程序打开（`dsh://…`、`https://…`、本地文件都行）；
3. `workingDirectory` 存在 → 打开资源管理器；
4. 只剩 `processName` → 尝试启动它。

## 自带的生产者：dsh 插件

`integrations/dsh-plugin` 是一个 DeepSeek Harness（dsh）Host 插件，
监听每一轮对话的 `turn/end`，把结果写进收件箱：

- `completed` → `success`，`aborted / interrupted / forked` → `cancelled`，
  其余（`blocked`、`error`、`max-tokens`…）→ `error`；
- **子代理的收尾不通知**，只有主会话结束才弹；
- 标题取自 `session/title` 事件，拿不到就退回 `sessionTitle` 服务，再退回「DSH 对话」。

安装（在 dsh 里）：

```
plugin_manager action=install_bundle target=<仓库路径>\integrations\dsh-plugin
```

配置（可选，改 `cordis.patch.yml` 的 `config` 或设环境变量）：

| 键 | 环境变量 | 默认 | 说明 |
| --- | --- | --- | --- |
| `enabled` | `TASKBARPULSE_NOTIFY=0` 关闭 | 开 | 总开关 |
| `notifyOnCancel` | — | 开 | 中止 / 中断是否也通知 |
| `titleFallback` | — | `DSH 对话` | 拿不到标题时的兜底 |
| `inboxDirectory` | `TASKBARPULSE_INBOX` | 见上 | 自定义收件箱目录 |

> 插件刻意**不导出 `Config` schema**：以 `link:` 安装的本地 bundle 没有自己的
> `node_modules`，`import z from '@deepseek-ai/schemastery'` 会直接 `ERR_MODULE_NOT_FOUND`，
> 而 Cordis 只要看到 `Config` 就会调 `Config.validate(config)`。所以配置改由环境变量 /
> 插件行 config 扁平读取。

## 自己写一个生产者

PowerShell：

```powershell
$dir = "$env:LOCALAPPDATA\TaskbarPulse\inbox"
New-Item -ItemType Directory -Force $dir | Out-Null
$evt = @{
  source = "training"; sourceLabel = "训练脚本"
  title = "train_v3 跑完了"; summary = "best PPL 12.4"; status = "success"
  processName = "WindowsTerminal"
  timestamp = (Get-Date).ToString("o")
} | ConvertTo-Json -Compress
Set-Content "$dir\evt-run.json" $evt -Encoding UTF8
```

Python：

```python
import json, os, time
d = os.path.join(os.environ["LOCALAPPDATA"], "TaskbarPulse", "inbox")
os.makedirs(d, exist_ok=True)
with open(os.path.join(d, "evt-run.json"), "w", encoding="utf-8") as f:
    json.dump({"events": [{"source": "notebook", "sourceLabel": "Notebook",
                           "title": "回测完成", "summary": "Sharpe 1.8",
                           "status": "success",
                           "timestamp": time.strftime("%Y-%m-%dT%H:%M:%SZ")}]}, f)
```

## 设置

`%APPDATA%\TaskbarPulse\settings.json` 里：

```jsonc
"agents": {
  "enabled": true,
  "showInPanel": true,      // 面板上显示 AI 角标
  "showPopup": true,        // 弹气泡
  "popupSeconds": 10,       // 气泡停留秒数
  "sources": ["dsh", "chatgpt", "doubao"],  // 只收这些来源
  "clickAction": "ActivateWindow"
},
"recentEvents": 20          // 右键 AI 按钮里保留多少条最近记录
```
