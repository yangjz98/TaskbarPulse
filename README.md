![TaskbarPulse](docs/screenshots/hero.png)

# TaskbarPulse

把「正在播放」做成 Windows 11 任务栏的一部分。

接管任务栏最左端（原本天气挂件那一段），显示封面、歌名、歌词、播放控制与进度条，
另外把 AI 助手的「完成」提示直接送到任务栏下方。

![面板与完成通知](docs/screenshots/panel-and-notification.png)

## 它能做什么

- **面板就是任务栏的一部分** —— 底色取自任务栏本身，没有边框和阴影，
  看起来像是任务栏自己长出来的。任务栏换成什么颜色它都跟着变。
- **播放器不限** —— 数据来自系统媒体控制（SMTC），网易云、QQ 音乐、酷狗、
  Spotify、Apple Music、汽水音乐……能接入系统媒体面板的都能显示。
- **歌词** —— 自动联网匹配，繁体转简体，可调时间偏移；也可以自己放 `.lrc` 文件。
- **AI 助手完成通知** —— 任务栏下方弹出通知卡，点一下回到那个窗口。
  支持 DeepSeek Harness、ChatGPT、豆包、opencode、WorkBuddy 等。
- **不挡路** —— 自动避让开始按钮和任务栏图标；任务栏换到上 / 下 / 左 / 右都跟着走。
- **不侵入系统** —— 不注入 explorer、不装驱动、不改系统设置，退出即干净。

## 安装

1. 到 [Releases](https://github.com/yangjz98/TaskbarPulse/releases) 下载 `TaskbarPulse-Setup-<版本>.exe`。
2. 双击运行，按向导走：
   - 可以改安装目录（默认 `%LOCALAPPDATA%\Programs\TaskbarPulse`）；
   - 可以选要不要桌面快捷方式、开始菜单快捷方式、开机自启。
3. 向导里有一页会提醒你先**关掉任务栏的小组件**（面板要占的就是那片天气的位置），
   点「打开任务栏设置」可以直接跳过去。
4. 装完托盘会出现蓝色圆环图标，任务栏最左端就是播放面板。

不需要管理员权限，也不需要装 .NET 运行时。卸载：设置 → 应用 → 已安装的应用 → 搜 TaskbarPulse。

> 喜欢绿色版的话，Releases 里另附 `TaskbarPulse-<版本>-win-x64.zip`，
> 解压到固定目录直接运行，功能完全一样。

## 设置里有什么

右键托盘图标 → 设置，五个页面：

| 页面 | 关键项 |
|---|---|
| 外观 | 显示封面 / 进度条 / 播放控制、面板跟随系统主题、**界面样式（深色 / 浅色 / 跟随系统）** |
| 位置与停靠 | 放哪块屏、面板宽度与厚度、浮层叠靠还是 AppBar |
| 歌词 | 歌词来源、显示位置、时间偏移、本地歌词目录 |
| AI 助手通知 | **免打扰**、提示条停留时长、显示哪些助手 |
| 启动与其它 | 开机自启、作者信息 |

## AI 助手通知怎么接

面板右侧的 ◉ 是通知入口：有新的完成事件时亮起角标，并在任务栏下方弹出通知卡。

- 点通知卡 → 回到那个窗口
- 点 ◉ → 看最近记录、打开收件箱目录、清空
- 设置里可逐个开关助手；**本机没装的默认不显示**

自带的 dsh 插件在 `integrations/dsh-plugin`。其它程序想接入，只要往
`%LOCALAPPDATA%\TaskbarPulse\inbox` 写一个 json —— 完整协议见
[docs/agent-events.md](docs/agent-events.md)。

## 常见问题

**面板不显示？**
没有播放内容时它会收成一个只有 ◉ 的小方块（仍能接收通知）。播点什么就展开。
连小方块都没有，就看数据目录里的 `logs\app-*.log`。

**支持 Windows 10 吗？**
只在 Windows 11 build 26200 上验证过。Windows 10 任务栏结构不同，遇到问题请开 issue 并附日志。

**配置在哪？**
`%APPDATA%\TaskbarPulse\settings.json`。大部分项在设置窗口里改就行。

**本地播放器认不出来（网页里的能认出来）？**
先确认播放器真的在播 —— 暂停状态下有些播放器会把标题清空。还不行就跑一次体检：

```powershell
"%LOCALAPPDATA%\Programs\TaskbarPulse\TaskbarPulse.exe" --diag
```

它会生成一份报告并自动打开所在目录。报告里的「媒体会话」一节会列出系统当前认得的所有播放器：如果那里一个都没有，说明播放器没有注册 Windows 媒体控件（SMTC），任何任务栏音乐面板都拿不到数据；如果列出来了但标题是空的，请把报告发上来。

设置里也能生成：**设置 → 启动与其它 → 遇到问题？ → 生成诊断报告**。

**收不到 AI 助手完成通知？**
通知不是程序自己编的 —— 需要有人往收件箱里写事件。常见的两种情况：

1. 那台机器上没装 dsh，也没有别的程序往 `%LOCALAPPDATA%\TaskbarPulse\inbox\` 写 json；
2. 装了但收件箱读不到（被安全软件拦、目录权限异常）。

先点 **设置 → AI 助手通知 → 发送测试通知**，看面板角标有没有 +1：变了说明链路是通的，问题在生产端；没变就把 `--diag` 报告发上来。

**只用一块屏但设置里显示了两块？（或反之）**
报告里的「显示器」一节会同时给出 Win32 枚举结果和系统活动路径数，数字对不上时会写进日志。

## 自己编译

需要 [.NET SDK 10](https://dotnet.microsoft.com/download)。

```powershell
git clone https://github.com/yangjz98/TaskbarPulse.git
cd TaskbarPulse
dotnet build src\TaskbarPulse.App\TaskbarPulse.App.csproj -c Release
```

打包发行版（自包含单文件 + zip）：

```powershell
scripts\build.ps1
```

## 作者

yangjz98 · [yangjz98@163.com](mailto:yangjz98@163.com)

遇到问题时附上数据目录里的 `logs\app-*.log`，一般能直接看出原因。

## 请我喝杯咖啡

这个项目没有任何广告、内购和遥测，纯业余时间维护。如果它每天帮你省下几次切窗口，可以请我喝一杯 —— 金额随意，心意到位就行。

<img src="docs/sponsor/wechat-pay.png" alt="微信收款码" width="180">

程序里也能扫码：**设置 → 启动与其它 → 关于**，点「☕ 请我喝杯咖啡」。

## 许可

MIT。歌词匹配用了 [Lyricify.Lyrics](https://github.com/WXRIW/Lyricify-Lyrics-Helper)（Apache-2.0）。
