# TaskbarPulse — 任务栏媒体脉动

把「正在播放」做成任务栏的一部分。TaskbarPulse 接管 Windows 11 任务栏最左端
（原本天气挂件的位置），显示封面、歌名、歌手、播放控制、进度条，并额外提供
**网易云一键红心**和**AI 助手完成通知**。

> 名字里的 "Pulse" 是**声音的脉动**（正在播放的那一下心跳），不是显卡的 "PulseAudio"，
> 也不是 AMD 的 "Pulse"。

```
┌──────────────────────────────────────────────────────────────┐
│ ▣ 茫            ⏮  ▶  ⏭  ♡  ◉            ⊞  🔍 搜索    … 13:00 │
│   李润祺                                                      │
└──────────────────────────────────────────────────────────────┘
  ↑ TaskbarPulse 占住的就是这里
```

![面板与完成通知](docs/screenshots/panel-and-notification.png)

## 特性

- **贴着任务栏，不是浮在它旁边** —— 面板覆盖在任务栏上，位置就是原天气挂件那一段。
  底色直接采样任务栏本身（量化取偏亮分位、按任务栏本色平铺），无圆角、无描边、无阴影，
  看起来就是任务栏的一部分，而不是"叠上去的一个程序"。
- **让位给开始按钮** —— 会先量出任务栏中间内容区（开始按钮 / 应用图标）的左边界，
  面板长度自动卡在这条线之内，图标再多也不会互相压住。
- **跟着任务栏换边** —— 任务栏拖到上 / 下 / 左 / 右，面板自动跟过去；竖向任务栏时整条旋转 90°，
  文字和按钮方向仍然正常。
- **数据源是系统 SMTC** —— 不绑定单一播放器，网易云、QQ 音乐、酷狗、Spotify、Apple Music、
  汽水音乐……只要接入了 Windows 系统媒体控制，都能显示。
- **不注入 explorer、不装驱动、不改任务栏** —— 就是一个普通 WPF 应用，退出即干净，
  不存在"改坏了要重启资源管理器"的风险。
- **网易云红心**（可选）—— 点面板上的 ♡ 就能把我喜欢的音乐加上 / 取消，
  走本地 NeteaseCloudMusicApi，不碰你的账号密码。
- **AI 助手完成通知** —— 面板上的 ◉ 亮起角标、任务栏下方弹气泡，点一下跳回那段对话。
  自带 dsh（DeepSeek Harness）插件，协议开放，任何程序写一个 json 就能接入。
  详见 [docs/agent-events.md](docs/agent-events.md)。
- **桌面让位可选** —— 默认"浮层叠靠"不挤动桌面窗口；也提供 AppBar 模式让桌面为面板让出空间。
- **开机自启、托盘控制** —— 托盘右键可显示 / 隐藏 / 重新停靠 / 打开设置 / 打开日志。

## 安装

### 方式一：下载发行包（推荐）

1. 到 [Releases](https://github.com/yangjz98/TaskbarPulse/releases) 下载 `TaskbarPulse-<版本>-win-x64.zip`。
2. 解压到任意目录（**不要**放桌面或 U 盘，自启会指向这个路径）。
3. 双击 `TaskbarPulse.exe` 运行。首次运行会在托盘出现蓝色图标。

不需要安装 .NET 运行时（发行包是自包含的）。

### 方式二：自己编译

需要 [.NET SDK 10](https://dotnet.microsoft.com/download)。

```powershell
git clone https://github.com/yangjz98/TaskbarPulse.git
cd TaskbarPulse
dotnet build src\TaskbarPulse.App\TaskbarPulse.App.csproj -c Release
dotnet run --project src\TaskbarPulse.App\TaskbarPulse.App.csproj
```

## 常见问题

**任务栏左上角原来有天气挂件，我该怎么关掉？**
设置 → 个性化 → 任务栏 → 关掉「小组件」。TaskbarPulse 不会替你去改系统设置。

**面板为什么不显示？**
播放器没有播放时，默认 `hideWhenNoMedia=true` 会隐藏面板。播点什么就能看到。
如果一直不出现：右键托盘图标 → 打开日志目录，看 `app-*.log` 里有没有
`任务栏几何：edge=...`。

**面板盖住了任务栏的开始按钮？**
把面板宽度调小（设置 → 位置 → 面板宽度），或者改用 AppBar 模式。

**支持 Windows 10 吗？**
理论可用（任务栏接口是同一套），但只在 Windows 11 build 26200 上验证过。
Windows 10 的任务栏结构差异较大，遇到问题请开 issue 附上日志。

**红心点了没反应？**
红心需要本地 NeteaseCloudMusicApi 服务，见下文「网易云集成」。没配的话点 ♡ 只会提示你。

## AI 助手完成通知

面板右侧那个 ◉ 按钮就是通知入口：有新的完成事件时亮起角标，并在任务栏下方弹出气泡。

```
┌──────────────────────────────────────────────────────────────┐
│ ▣ 茫            ⏮  ▶  ⏭  ♡  ◉²          ⊞  🔍 搜索          │
│   李润祺                                                      │
├──────────────────────────────────────────────────────────────┤
│ ✓ 云音乐仪表盘插件开发        ✕ 周报生成                       │
│   dsh · 点击回到对话            chatgpt · 点击打开             │
└──────────────────────────────────────────────────────────────┘
```

- 点气泡或点 ◉ 里的条目 → 回到那个窗口 / 打开那个链接；
- 点 ◉ 还能看最近 20 条记录、打开收件箱目录；
- 子代理的收尾不会打扰你，只有主会话结束才通知。

自带 **dsh 插件**（`integrations/dsh-plugin`），监听每轮对话的 `turn/end`：

```powershell
# 在 dsh 里执行
plugin_manager action=install_bundle target=<仓库路径>\integrations\dsh-plugin
```

其它助手（ChatGPT 桌面版、豆包…）以及任何脚本，只要往收件箱写一个 json 就能接入，
完整协议、字段说明和 PowerShell / Python 示例见 **[docs/agent-events.md](docs/agent-events.md)**。

## 网易云集成（可选）

TaskbarPulse 不内置网易云账号密码，它只调用**你自己在本机跑起来的** OpenAPI 服务。

1. 去 <https://github.com/Binaryify/NeteaseCloudMusicApi> 按说明跑起来（默认 `http://127.0.0.1:3000`）。
2. 在浏览器里登录一次网易云，从开发者工具 → Application → Cookies 复制包含 `MUSIC_U` 的整串 cookie。
3. TaskbarPulse 设置 → 数据源 → 勾选「启用网易云深度集成」，填 API 地址与 Cookie，点「测试网易云接口」。
4. 之后在网易云音乐里播歌，点面板上的 ♡ 就会改红心状态。

> 说明：网易云客户端上报给系统媒体控制的信息里**只有歌名和歌手，没有歌曲 ID**，
> 所以 TaskbarPulse 是用「歌名 + 歌手」去搜索反查 ID 的。查不到时不会乱点，
> 只会提示"在网易云里找不到这首歌"。

## 配置

配置文件在 `%APPDATA%\TaskbarPulse\settings.json`，改完保存后重启程序生效（部分项设置窗里改了会即时生效）。

```jsonc
{
  "enabled": true,             // 总开关
  "hideWhenNoMedia": true,     // 没在播放时隐藏面板
  "dockMode": "Overlay",       // Overlay = 浮层叠靠；AppBar = 让桌面让位
  "edgeHint": "Unknown",       // Unknown = 跟随任务栏
  "align": "Left",
  "panelWidth": 300,           // 面板逻辑宽度
  "thicknessRatio": 0.86,      // 面板高度占任务栏高度的比例
  "showAlbumArt": true,
  "showProgress": true,
  "showTime": true,
  "showControls": true,
  "showLikeButton": true,
  "scrollTitle": true,
  "scrollSpeed": 0.6,
  "accentColor": "#31A0F0",
  "accentFollowsArtwork": true, // 强调色跟随封面主色
  "followSystemTheme": true,
  "useArtworkBackground": true, // 封面毛玻璃做背景
  "coverCornerRadius": 6,
  "doubleClickToOpenPlayer": true,
  "startWithWindows": true,
  "ignoredApps": [],           // 例如 ["spotify.exe"]，忽略某些播放器
  "agents": {                  // AI 助手完成通知
    "enabled": true,
    "showInPanel": true,       // 面板上显示 AI 角标
    "showPopup": true,         // 弹气泡
    "popupSeconds": 10,        // 气泡停留秒数
    "sources": ["dsh", "chatgpt", "doubao"],
    "clickAction": "ActivateWindow"   // ActivateWindow / OpenLink / Dismiss
  },
  "recentEvents": 20,          // 右键 AI 按钮里保留多少条最近记录
  "netease": {
    "enabled": false,
    "apiBaseUrl": "http://127.0.0.1:3000",
    "cookie": "",
    "userId": "",
    "likePlaylistId": "",
    "preferLyrics": true
  }
}
```

## 技术实现

| 问题 | 做法 |
| --- | --- |
| 面板放哪 | `Shell_TrayWnd` 的窗口矩形 + 显示器矩形推出停靠边，面板贴着任务栏的**起端**覆盖上去 |
| 怎么跟任务栏走 | `SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE)` 监听任务栏移动/改尺寸，另加 1.2s 定时兜底，两种情况都覆盖 |
| 怎么不压住图标 | 枚举任务栏子窗口（用 `GetClientRect` 排除合成宿主），量出中间内容区的最左边界，面板长度卡在它之内；靠左布局时再按 35% 收紧 |
| 怎么像任务栏而不是贴纸 | 截一段任务栏（避开面板自身 / 高光边 / 托盘）按亮度分位取色，按该本色平铺，**不整条半透明**（半透明会被 DWM 合成叠成一层更亮的雾） |
| 竖向任务栏 | 面板主体保持横向排版，用 WPF `LayoutTransform` 整体旋转 90°/270° |
| 读播放信息 | `GlobalSystemMediaTransportControlsSessionManager`（WinRT SMTC） |
| 读封面 | SMTC `Thumbnail` 流 → `DataReader` → BitmapImage；非常规格式用 System.Drawing 转 PNG |
| 毛玻璃背景 | 封面缩到 64×64，压黑，两次 box blur，再叠一层实色渐变保证不透明 |
| AI 通知投递 | 收件箱目录 + 1s 轮询 + `FileSystemWatcher`，读到即删；生产者先写 `.tmp` 再改名，避免读到半截 |
| 不抢焦点 | `WS_EX_NOACTIVATE` + `WS_EX_TOOLWINDOW`，窗口不出现在 Alt+Tab |
| 防穿透 | 浮层模式用不透明底，避免把下面的桌面窗口内容透出来 |

## 项目结构

```
src/TaskbarPulse.App/
  Interop/           Win32 P/Invoke（窗口、显示器、AppBar、WinEvent）
  Taskbar/           任务栏探测与几何（TaskbarLocator / TaskbarSnapshot / AppBarDock）
  Media/             SMTC 媒体服务、媒体快照模型
  Netease/           网易云 OpenAPI 客户端
  Agents/            AI 助手完成通知（收件箱、气泡、点击定位）
  Settings/          配置模型与持久化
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
- [x] 网易云红心
- [x] AI 助手完成通知（dsh 插件 + 开放事件协议）
- [ ] ChatGPT 桌面版 / 豆包 的开箱适配
- [ ] 歌词（走 NeteaseCloudMusicApi `/lyric`，逐行滚动）
- [ ] 微信 / QQ 重要联系人消息提醒与快捷回复
- [ ] 多显示器支持

## 致谢

- [TaskbarLyrics](https://github.com/ANYNC/TaskbarLyrics) —— 任务栏子窗体定位与顺序恢复的思路来源
- [NeteaseCloudMusicApi](https://github.com/Binaryify/NeteaseCloudMusicApi) —— 网易云 OpenAPI 服务
- [TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) —— 早年在任务栏里做浮层的先行者

## 许可

MIT
