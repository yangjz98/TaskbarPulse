# TaskbarPulse — 任务栏媒体脉动

把「正在播放」做成任务栏的一部分。TaskbarPulse 接管 Windows 11 任务栏最左端
（原本天气挂件的位置），显示封面、歌名、歌词、播放控制与进度条，并额外提供
**AI 助手完成通知**（dsh / ChatGPT / 豆包 / opencode / WorkBuddy…）。

> 名字里的 "Pulse" 是**声音的脉动**（正在播放的那一下心跳），不是显卡的 "PulseAudio"，
> 也不是 AMD 的 "Pulse"。

```
┌──────────────────────────────────────────────────────────────┐
│ ▣ 茫            ⏮  ▶  ⏭  ◉²           ⊞  🔍 搜索    … 13:00 │
│   落了灰尘的那本书                                            │
└──────────────────────────────────────────────────────────────┘
  ↑ TaskbarPulse 占住的就是这里
```

![面板与完成通知](docs/screenshots/panel-and-notification.png)

> 上图：正在播放时面板展开成「封面 / 歌名 / 歌词 / 播放控制」，
> 右上角 ◉ 上的角标表示有未读的完成通知；下方是 AI 助手完成通知卡。
> 没有播放内容时，面板会收成只剩一个 ◉ 的小方块，仍然可以点开助手面板。

## 特性

- **贴着任务栏，不是浮在它旁边** —— 面板以任务栏的子窗口存在（`SetParent`），
  所以能稳定画在任务栏**之上**，位置就是原天气挂件那一段。
  底色取自**紧挨面板右侧那一小条任务栏**（众数取值），面板再原色平铺，
  无圆角、无描边、无阴影、不叠任何蒙层 —— 视觉上等于透明，任务栏换成什么颜色
  （深色 / 浅色 / 强调色 / 跟随壁纸）它都自动跟着变。
- **跟随系统深浅色** —— 系统切主题时面板底色、文字、图标、通知卡、设置窗一起变，
  运行中切换也立刻生效（不需要重启）。
- **界面样式可选** —— 设置里可以把浮层（设置窗口 / 通知卡 / 助手卡片 / 右键菜单）
  固定为**深色**或**浅色**，也可以跟随系统。面板底色不受影响，永远跟任务栏一致。
- **免打扰** —— 开了之后完成事件照样记角标，但不弹提示条，开会 / 录屏 / 全屏游戏时用。
- **让位给开始按钮** —— 会枚举任务栏子窗口量出内容区（开始按钮 / 应用图标）的左边界，
  面板长度自动卡在这条线之内；空间实在不够时宁可把面板压窄，也绝不压住开始按钮。
  图标再多、面板再宽都不会互相遮挡。
- **跟着任务栏换边** —— 任务栏拖到上 / 下 / 左 / 右，面板自动跟过去；竖向任务栏时整条旋转 90°，
  文字和按钮方向仍然正常。多显示器时可以分别指定面板与气泡显示在哪块屏。
- **数据源是系统 SMTC** —— 不绑定单一播放器，网易云、QQ 音乐、酷狗、Spotify、Apple Music、
  汽水音乐……只要接入了 Windows 系统媒体控制，都能显示。
- **歌词** —— 自动多源匹配（本地 `.lrc` → 网易云 / QQ 音乐 / LRCLIB），走
  [Lyricify.Lyrics](https://github.com/WXRIW/Lyricify-Lyrics-Helper)，
  繁体自动转简体，支持时间偏移与本地歌词目录。歌词默认顶替歌手行，也可改成面板下方单独弹出。
- **AI 助手完成通知** —— 面板上的 ◉ 亮起角标、任务栏下方弹出 Win11 风格通知卡，
  点一下回到那个窗口。支持 dsh（DeepSeek Harness）、ChatGPT、豆包、opencode、WorkBuddy、
  Claude、Cursor、Gemini、Trae；**没装的助手默认不显示**，设置里可逐个开关。
  自带 dsh 插件，协议开放，任何程序写一个 json 就能接入，
  详见 [docs/agent-events.md](docs/agent-events.md)。
- **不注入 explorer、不装驱动、不改系统设置** —— 不 hook、不打补丁，退出即干净。
- **桌面让位可选** —— 默认「浮层叠靠」不挤动桌面窗口；也提供 AppBar 模式让桌面为面板让出空间。
- **单实例** —— 重复启动不会多开：第二次启动只会唤醒已有实例（再带 `--settings` 就打开设置窗）。
- **开机自启、托盘控制** —— 托盘右键可显示 / 隐藏 / 重新停靠 / 打开设置 / 打开数据目录。

## 安装

### 方式一：下载发行包（推荐）

1. 到 [Releases](https://github.com/yangjz98/TaskbarPulse/releases) 下载 `TaskbarPulse-<版本>-win-x64.zip`。
2. 解压到任意目录（**不要**放桌面或 U 盘，自启会指向这个路径）。
3. 双击 `TaskbarPulse.exe` 运行。首次运行会在托盘出现蓝色圆环图标。

不需要安装 .NET 运行时（发行包是自包含的）。

### 方式二：自己编译

需要 [.NET SDK 10](https://dotnet.microsoft.com/download)。

```powershell
git clone https://github.com/yangjz98/TaskbarPulse.git
cd TaskbarPulse
dotnet build src\TaskbarPulse.App\TaskbarPulse.App.csproj -c Release
dotnet run --project src\TaskbarPulse.App\TaskbarPulse.App.csproj
```

打包发行版（自包含单文件 + zip）：

```powershell
scripts\build.ps1
```

## 常见问题

**任务栏左上角原来有天气挂件，我该怎么关掉？**
设置 → 个性化 → 任务栏 → 关掉「小组件」。TaskbarPulse 不会替你去改系统设置。

**面板为什么不显示？**
播放器没有播放时，默认 `hideWhenNoMedia=true` 会把面板收成一个只有 ◉ 的小方块
（这样你仍能收到助手通知）。播点什么就会展开。
如果连小方块都没有：右键托盘图标 → 打开数据目录，看 `logs\app-*.log` 里有没有
`任务栏几何：edge=...` 和 `面板已挂成任务栏子窗口`。

**面板盖住了任务栏的开始按钮？**
正常情况不会 —— 面板长度是按「开始按钮左边界」算出来的。如果你手动把
`panelWidth` 调得比可用空间还大，面板会被自动压窄（日志里有 `面板长度：...` 一行）。
实在想要更宽，就把任务栏改成图标靠左之外的居中布局，或用 AppBar 模式。

**支持 Windows 10 吗？**
理论可用（任务栏接口是同一套），但只在 Windows 11 build 26200 上验证过。
Windows 10 的任务栏结构差异较大，遇到问题请开 issue 附上日志。

**为什么托盘图标要取 20×20 那一帧？**
125% 缩放下任务栏托盘实际就画 20px。`app.ico` 里 16/20/24/32/40/48/64/128/256
每一帧都是**单独按该尺寸重画**的矢量，不是缩放大图，所以小尺寸下也不会糊。

## AI 助手完成通知

面板右侧那个 ◉ 按钮就是通知入口：有新的完成事件时亮起角标，并在任务栏下方弹出通知卡。

```
┌──────────────────────────────────────────────────────────────┐
│ ▣ 茫            ⏮  ▶  ⏭  ◉²           ⊞  🔍 搜索           │
│   落了灰尘的那本书                                            │
├──────────────────────────────────────────────────────────────┤
│ [dsh] DeepSeek Harness                           18:16        │
│   ✓  云音乐仪表盘插件开发                                     │
│      本轮已完成 · 18:16                                       │
└──────────────────────────────────────────────────────────────┘
```

- 点通知卡 → 回到那个窗口（能定位到具体会话时优先走深链接）；
- 点 ◉ → 看最近记录、打开收件箱目录、清空；
- 子代理的收尾不会打扰你，只有主会话结束才通知；
- 每个助手显示的还是它**自己的真实图标**（从 exe 里提取）。

自带 **dsh 插件**（`integrations/dsh-plugin`），监听每轮对话的 `turn/end`：

```powershell
# 在 dsh 里执行
plugin_manager action=install_bundle target=<仓库路径>\integrations\dsh-plugin
```

其它助手以及任何脚本，只要往收件箱写一个 json 就能接入，
完整协议、字段说明和 PowerShell / Python 示例见 **[docs/agent-events.md](docs/agent-events.md)**。

设置 → AI 助手通知 → 「显示哪些助手」里可以逐个开关；**本机没检测到的默认不显示**，
装好新助手后重新打开设置就能看到它。

## 配置

配置文件在 `%APPDATA%\TaskbarPulse\settings.json`，改完保存后重启程序生效（部分项设置窗里改了会即时生效）。

```jsonc
{
  "enabled": true,             // 总开关
  "hideWhenNoMedia": true,     // 没在播放时收成一个小方块（仍保留助手按钮）
  "dockMode": "Overlay",       // Overlay = 挂成任务栏子窗口；AppBar = 让桌面让位
  "edgeHint": "Unknown",       // Unknown = 跟随任务栏
  "align": "Left",
  "panelWidth": 300,           // 面板逻辑宽度（空间不够时会被自动压窄）
  "thicknessRatio": 0.86,      // 面板高度占任务栏高度的比例
  "panelMonitor": "Primary",   // 面板显示在哪块屏：Primary / Specific
  "panelMonitorIndex": 0,
  "showAlbumArt": true,
  "showProgress": true,
  "showTime": true,
  "showControls": true,
  "scrollTitle": true,
  "scrollSpeed": 0.6,
  "accentColor": "#31A0F0",
  "accentFollowsArtwork": true, // 强调色跟随封面主色
  "followSystemTheme": true,    // 跟随系统浅色/深色，运行中切换也会立刻生效
  "doubleClickToOpenPlayer": true,
  "startWithWindows": true,
  "ignoredApps": [],           // 例如 ["spotify.exe"]，忽略某些播放器
  "lyricSource": "Auto",       // Auto / Local / Off
  "lyricPlacement": "InPanel", // InPanel 顶替歌手行；Below 面板下方单独弹出
  "lyricOffsetMilliseconds": 0,// 正数 = 歌词提前
  "lyricFontSize": 11,
  "lyricLocalDirectory": "",   // Auto/Local 时优先在这里找「歌手 - 歌名.lrc」
  "agents": {                  // AI 助手完成通知
    "enabled": true,
    "showInPanel": true,       // 面板上显示 ◉ 角标
    "showPopup": true,         // 弹通知卡
    "popupSeconds": 10,        // 停留秒数
    "popupMonitor": "Primary", // 气泡显示在哪块屏（与面板相互独立）
    "sources": ["dsh", "chatgpt", "doubao"],
    "agentVisibility": { },    // 键是助手 id；不写 = 装了才显示，true/false = 强制
    "doNotDisturb": false,     // 免打扰：只记角标，不弹提示条
    "theme": "System",         // 界面样式：Dark / Light / System（只影响浮层，不影响面板）
    "clickAction": "ActivateWindow"   // ActivateWindow / OpenLink / Dismiss
  },
  "recentEvents": 20,          // ◉ 里保留多少条最近记录
  "verbose": false             // 打开后日志里会有歌词取词、面板长度等细节
}
```

## 技术实现

| 问题 | 做法 |
| --- | --- |
| 面板放哪 | `Shell_TrayWnd` 的窗口矩形 + 显示器矩形推出停靠边，面板贴着任务栏的**起端**覆盖上去 |
| 怎么画在任务栏之上 | 把面板 `SetParent` 成 `Shell_TrayWnd` 的 `WS_CHILD` 子窗口，再用 `SetWindowPos` 定位。浮层（`HWND_TOPMOST`）会被任务栏的合成层盖住，这是唯一稳定的做法 |
| 怎么跟任务栏走 | `SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE)` 监听任务栏移动/改尺寸，另加 1.2s 定时兜底 |
| 挂接不打断渲染 | `IsAttached` 完全信任缓存，不在每次 tick 重复 `SetParent`（重复挂接会打断 WPF 渲染管线） |
| 怎么不压住图标 | 枚举任务栏子窗口（跳过面板自己，用 `GetClientRect` 排除合成宿主），量出内容区最左边界。开始按钮在 Win11 里 `IsWindowVisible` 为 false（由合成层绘制），按类名单独计入 |
| 怎么像任务栏而不是贴纸 | 截一段任务栏（避开面板自身 / 高光边 / 托盘）按亮度分位取色，按该本色平铺，**不整条半透明**（半透明会被 DWM 合成叠成一层更亮的雾） |
| 竖向任务栏 | 面板主体保持横向排版，用 WPF `LayoutTransform` 整体旋转 90°/270° |
| 读播放信息 | `GlobalSystemMediaTransportControlsSessionManager`（WinRT SMTC） |
| 读封面 | SMTC `Thumbnail` 流 → `DataReader` → BitmapImage；非常规格式用 System.Drawing 转 PNG |
| 圆形封面 | 给 `Image` 设 `Clip = EllipseGeometry`（`Border.CornerRadius` 不裁剪子元素） |
| 歌词 | `Lyricify.Lyrics.Helper` 做多源搜索，`LrcParser` 解析；暂停时 SMTC 位置为 0，用锚点行兜底 |
| 繁转简 | `CHTCHSConv` 的 `ChineseConverter`（中文行才转，带高频繁体字预筛） |
| AI 通知投递 | 收件箱目录 + 1s 轮询 + `FileSystemWatcher`，读到即删；生产者先写 `.tmp` 再改名，避免读到半截 |
| 点击回到会话 | 本地 TCP 桥（`127.0.0.1:17891`）+ dsh 渲染层轮询，调 `uiWorkspace.openSession(id)`；拿不到就退回「激活窗口」 |
| 单实例 | `Local\TaskbarPulse.Instance` 互斥量 + `Local\TaskbarPulse.Wake` 唤醒事件 |
| 不抢焦点 | `WS_EX_NOACTIVATE` + `WS_EX_TOOLWINDOW`，窗口不出现在 Alt+Tab |
| 自绘 Win11 控件 | 设置窗 / 菜单 / 对话框 / 通知卡全部代码构建，图标用 `Segoe Fluent Icons` |

## 项目结构

```
src/TaskbarPulse.App/
  Interop/           Win32 P/Invoke（窗口、显示器、AppBar、WinEvent）
  Taskbar/           任务栏探测与几何（TaskbarLocator / TaskbarSnapshot / TaskbarChildHost / AppBarDock）
  Media/             SMTC 媒体服务、媒体快照模型
  Lyrics/            LRC 解析与多源取词（Lyricify）
  Agents/            AI 助手完成通知（收件箱、气泡、导航桥、助手探测）
  Settings/          配置模型与持久化
  Widgets/           Win11 风格控件（Fluent / 对话框 / 菜单 / 通知卡 / 助手图标）
  ScreenSampler.cs   屏上取色（让面板底色对齐任务栏）
  MainWindow.xaml.cs 面板本体（纯代码构建 UI）
  SettingsWindow.cs  设置窗
  TrayIcon.cs        托盘图标与菜单
src/TaskbarPulse.Tests/
  TaskbarGeometryTests.cs  四个方向的停靠几何单测
integrations/dsh-plugin/   dsh（DeepSeek Harness）完成通知插件
docs/agent-events.md       AI 完成通知的事件协议
scripts/build.ps1          一键编译 + 打包
```

## 路线图

- [x] 面板贴任务栏、跟随换边
- [x] SMTC 播放信息与控制
- [x] AI 助手完成通知（dsh 插件 + 开放事件协议）
- [x] 歌词（多源匹配 + 繁转简 + 本地目录）
- [x] 多显示器（面板与气泡各自选屏）
- [x] 单实例、开机自启、统一图标
- [x] 助手显示开关（没装的不显示）
- [ ] 微信 / QQ 重要联系人消息提醒与快捷回复
- [ ] 逐字歌词、双语对照
- [ ] 深链接跳转到具体会话（等 dsh 渲染层提供入口）

## 致谢

- [TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics) —— 任务栏子窗体定位与顺序恢复的思路来源
- [Lyricify.Lyrics.Helper](https://github.com/WXRIW/Lyricify-Lyrics-Helper) —— 歌词多源搜索与解析
- [TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) —— 早年在任务栏里做浮层的先行者

## 许可

MIT
