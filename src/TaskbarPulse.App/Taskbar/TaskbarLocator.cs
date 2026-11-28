namespace TaskbarPulse;

/// <summary>枚举主任务栏与各显示器的副任务栏，读取几何与工作区。</summary>
public static class TaskbarLocator
{
    private const string PrimaryTaskbarClass = "Shell_TrayWnd";
    private const string SecondaryTaskbarClass = "Shell_SecondaryTrayWnd";

    /// <summary>列出当前所有任务栏窗口（主 + 副）。</summary>
    public static IReadOnlyList<nint> FindTaskbarWindows()
    {
        var list = new List<nint>();
        var primary = NativeMethods.FindWindowW(PrimaryTaskbarClass, null);
        if (primary != nint.Zero)
        {
            list.Add(primary);
        }

        var current = nint.Zero;
        while (true)
        {
            current = NativeMethods.FindWindowExW(nint.Zero, current, SecondaryTaskbarClass, null);
            if (current == nint.Zero)
            {
                break;
            }

            list.Add(current);
        }

        return list;
    }

    /// <summary>
    /// 找指定显示器上的任务栏窗口。
    ///
    /// 多屏时每块屏都有自己的任务栏：主屏是 `Shell_TrayWnd`，
    /// 其余屏各有一个 `Shell_SecondaryTrayWnd`。面板要贴到「用户选的那块屏」，
    /// 就必须先按显示器筛出那个窗口，不能一律用主任务栏。
    ///
    /// 找不到匹配屏幕的任务栏时退回主任务栏 —— 宁可位置不对，也好过面板直接消失。
    /// </summary>
    public static nint FindTaskbarForMonitor(MonitorInfo monitor)
    {
        var candidates = FindTaskbarWindows();
        if (candidates.Count == 0)
        {
            return nint.Zero;
        }

        // 先按显示器句柄精确匹配（同一个 MONITORINFOEXW 的 szDevice 更稳，但句柄最直接）。
        foreach (var candidate in candidates)
        {
            var handle = NativeMethods.MonitorFromWindow(candidate, NativeMethods.MONITOR_DEFAULTTONEAREST);
            if (MonitorMethods.TryGetMonitorFull(handle, out var info) &&
                !string.IsNullOrWhiteSpace(monitor.Device) &&
                string.Equals(info.szDevice, monitor.Device, StringComparison.OrdinalIgnoreCase))
            {
                return candidate;
            }
        }

        // 次选：比较任务栏矩形是否落在该显示器范围内。
        foreach (var candidate in candidates)
        {
            if (NativeMethods.GetWindowRect(candidate, out var rect))
            {
                var centerX = monitor.Bounds.Left + (monitor.Bounds.Width / 2);
                var centerY = monitor.Bounds.Top + (monitor.Bounds.Height / 2);
                if (centerX >= rect.Left && centerX <= rect.Right &&
                    centerY >= monitor.Bounds.Top - rect.Height && centerY <= monitor.Bounds.Bottom + rect.Height)
                {
                    return candidate;
                }
            }
        }

        return candidates[0];
    }

    /// <summary>探测某个任务栏窗口当前的几何信息。</summary>
    public static TaskbarSnapshot Describe(nint taskbarHandle)
    {
        if (taskbarHandle == nint.Zero || !NativeMethods.IsWindow(taskbarHandle))
        {
            return TaskbarSnapshot.Empty;
        }

        if (!NativeMethods.GetWindowRect(taskbarHandle, out var taskbarRect))
        {
            return TaskbarSnapshot.Empty;
        }

        var monitor = NativeMethods.MonitorFromWindow(taskbarHandle, NativeMethods.MONITOR_DEFAULTTONEAREST);
        NativeMethods.RECT monitorRect;
        NativeMethods.RECT workArea;
        string device;
        if (MonitorMethods.TryGetMonitorFull(monitor, out var full))
        {
            monitorRect = full.rcMonitor;
            workArea = full.rcWork;
            device = full.szDevice ?? string.Empty;
        }
        else
        {
            monitorRect = taskbarRect;
            workArea = taskbarRect;
            device = string.Empty;
        }

        return new TaskbarSnapshot(
            taskbarHandle,
            monitor,
            DetectEdge(taskbarRect, monitorRect),
            taskbarRect,
            monitorRect,
            workArea,
            device);
    }

    /// <summary>
    /// 量出任务栏上「已经被占用」的起端宽度：开始按钮、搜索框、任务视图这些
    /// 由 explorer 自己画的部分。
    ///
    /// 为什么要量：Win11 把开始按钮放在任务栏**左中**（居中图标模式下它不是从 x=0 开始），
    /// 面板如果死板地从 x=0 铺开，就会和开始按钮叠在一起 —— 用户报的就是这个问题。
    /// 所以这里去找 explorer 放在任务栏里的子窗口（`Start`、`TrayDummySearchControl`、
    /// `ReBarWindow32` 等），取它们最靠前的那条边作为面板的起点。
    ///
    /// 找不到子窗口时返回 0，调用方回退到「贴任务栏起端」的默认行为。
    /// </summary>
    public static int MeasureOccupiedLead(nint taskbarHandle, TaskbarSnapshot snapshot)
    {
        if (taskbarHandle == nint.Zero || !snapshot.IsValid)
        {
            return 0;
        }

        var origin = snapshot.Edge switch
        {
            TaskbarEdge.Left => snapshot.TaskbarRect.Left,
            _ => snapshot.TaskbarRect.Left,
        };
        var verticalOrigin = snapshot.TaskbarRect.Top;

        var nearest = int.MaxValue;
        var child = NativeMethods.GetWindow(taskbarHandle, NativeMethods.GW_CHILD);
        while (child != nint.Zero)
        {
            if (NativeMethods.IsWindowVisible(child) &&
                NativeMethods.GetWindowRect(child, out var rect))
            {
                // 内容宿主窗口是整条任务栏大小，不参与占位计算。
                if (rect.Width > 0 && rect.Height > 0 &&
                    !(rect.Width >= snapshot.TaskbarRect.Width - 4 && rect.Height >= snapshot.TaskbarRect.Height - 4))
                {
                    var lead = snapshot.IsVertical ? rect.Top - verticalOrigin : rect.Left - origin;
                    if (lead >= 0 && lead < nearest)
                    {
                        nearest = lead;
                    }
                }
            }

            child = NativeMethods.GetWindow(child, NativeMethods.GW_HWNDNEXT);
        }

        return nearest == int.MaxValue ? 0 : nearest;
    }

    /// <summary>
    /// 量出任务栏**中间那一段内容**（开始按钮、搜索框、应用图标区）在沿任务栏方向上
    /// 占据的起始位置，用来给面板「卡上限」。
    ///
    /// 只取起点不取终点，是因为右上角的托盘区（`TrayNotifyWnd`）永远存在，
    /// 取终点会把整条任务栏都算成占用区。起点之后到托盘之前才是真正的图标区。
    ///
    /// 注意 `Windows.UI.Core.CoreWindow`：它是 XAML 内容的承载窗口，Win11 上经常
    /// 以 0,0-52428,52428 这种「由内容撑满」的尺寸挂着，绝对矩形毫无意义，
    /// 必须用**客户区**算（真实客户区就是任务栏宽度），所以这里只用客户区做判断。
    ///
    /// 为什么不用「把任务栏内容推走」的做法：试过 SetWindowPos 挪 `ReBarWindow32`，
    /// 单次能挪动，但 explorer 每次重排都会弹回原位，用户看到的是一跳一跳；
    /// 而且开始按钮和图标是同一条 XAML 合成宿主画的，挪子窗口也挪不齐。
    /// 所以改成**面板让位**：面板从起端开始长，长度上限是中间内容区的最左边界。
    /// </summary>
    /// <returns>内容区起点（屏幕物理像素）；找不到可识别的子窗口时返回 null。</returns>
    public static int? MeasureContentLead(nint taskbarHandle, TaskbarSnapshot snapshot, nint ignoreChild = default)
    {
        if (taskbarHandle == nint.Zero || !snapshot.IsValid)
        {
            return null;
        }

        var axisOrigin = snapshot.IsVertical ? snapshot.TaskbarRect.Top : snapshot.TaskbarRect.Left;
        var axisLimit = snapshot.IsVertical ? snapshot.TaskbarRect.Bottom : snapshot.TaskbarRect.Right;
        var axisThickness = snapshot.IsVertical ? snapshot.TaskbarRect.Width : snapshot.TaskbarRect.Height;

        var lead = int.MaxValue;

        var child = NativeMethods.GetWindow(taskbarHandle, NativeMethods.GW_CHILD);
        while (child != nint.Zero)
        {
            // 跳过面板自己。
            //
            // 面板是用 SetParent 挂成任务栏子窗口的，于是它也出现在这条枚举里 ——
            // 而它贴在起端（x≈8），会被当成"内容区最左边界"，
            // 量出来的 lead 就是 8，随后 available 变成负数，
            // 避让计算永远判定"没空间"、直接回落到设置宽度。
            // 否则就是把面板自己当成了障碍物。
            if (child != ignoreChild)
            {
                var className = ClassNameOf(child);

                // 开始按钮在 Win11 里不是"可见窗口"：真正的绘制由
                // Windows.UI.Composition.DesktopWindowContentBridge 合成，
                // Start 只是个占位子窗口（IsWindowVisible 返回 false）。
                // 但它的矩形是准的，必须算进去 —— 否则面板会一路长过去把开始按钮盖掉。
                var occupiesSpace = NativeMethods.IsWindowVisible(child) || IsKnownContentClass(className);

                if (occupiesSpace &&
                    NativeMethods.GetWindowRect(child, out var rect) &&
                    NativeMethods.GetClientRect(child, out var client) &&
                    client.Width > 0 && client.Height > 0)
                {
                    // 用客户区判断"这条窗口是不是内容宿主"：外框矩形可能是虚拟化的大数。
                    var childThickness = snapshot.IsVertical ? client.Width : client.Height;
                    var childSpan = snapshot.IsVertical ? client.Height : client.Width;
                    var isHost = childSpan >= axisThickness * 20;

                    // 太薄的是任务栏边框/阴影，不是内容。
                    if (!isHost && childThickness > axisThickness / 3)
                    {
                        var childStart = snapshot.IsVertical ? rect.Top : rect.Left;
                        var childEnd = snapshot.IsVertical ? rect.Bottom : rect.Right;
                        if (childStart >= axisOrigin - 2 && childEnd <= axisLimit + 2 && childStart < lead)
                        {
                            lead = childStart;
                        }
                    }
                }
            }

            child = NativeMethods.GetWindow(child, NativeMethods.GW_HWNDNEXT);
        }

        return lead == int.MaxValue ? null : lead;
    }

    /// <summary>任务栏上「可能不可见但确实占位」的子窗口类名。</summary>
    private static bool IsKnownContentClass(string className) =>
        className is "Start" or "ReBarWindow32" or "TrayNotifyWnd";

    private static string ClassNameOf(nint hwnd)
    {
        var buffer = new System.Text.StringBuilder(64);
        return NativeMethods.GetClassNameW(hwnd, buffer, buffer.Capacity) > 0
            ? buffer.ToString()
            : string.Empty;
    }

    /// <summary>
    /// 当前任务栏是否使用「图标居中」布局（Win11 默认）。
    ///
    /// 为什么要区分：居中对齐开始按钮时，任务栏左侧是一大片空白，
    /// 面板之所以能安稳贴在最左端（复刻天气挂件的位置），靠的就是这片空白。
    /// 而开始/图标靠左布局（`TaskbarAl = 0`）时，图标直接从起端开始排，
    /// 面板没有任何空位 —— 这时再贴左就会压住第一个图标。
    /// 读取 `HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced`
    /// 的 `TaskbarAl`（1 = 居中，0 或缺失 = 靠左）。
    /// </summary>
    public static bool IsCenterAligned()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            var value = key?.GetValue("TaskbarAl");
            return value switch
            {
                int i => i != 0,
                _ => true,
            };
        }
        catch (Exception ex)
        {
            Log.Warn($"读取 TaskbarAl 失败：{ex.Message}");
            return true;
        }
    }

    /// <summary>根据任务栏矩形相对显示器边界的位置推断停靠边。</summary>
    public static TaskbarEdge DetectEdge(NativeMethods.RECT taskbar, NativeMethods.RECT monitor)
    {
        var toTop = Math.Abs(taskbar.Top - monitor.Top);
        var toBottom = Math.Abs(monitor.Bottom - taskbar.Bottom);
        var toLeft = Math.Abs(taskbar.Left - monitor.Left);
        var toRight = Math.Abs(monitor.Right - taskbar.Right);

        var best = Math.Min(Math.Min(toTop, toBottom), Math.Min(toLeft, toRight));
        if (taskbar.Width >= taskbar.Height)
        {
            if (best == toTop || (best == toBottom && toTop < 2))
            {
                return TaskbarEdge.Top;
            }

            if (best == toBottom)
            {
                return TaskbarEdge.Bottom;
            }

            return taskbar.Top <= monitor.Top + (monitor.Height / 2) ? TaskbarEdge.Top : TaskbarEdge.Bottom;
        }

        if (best == toLeft)
        {
            return TaskbarEdge.Left;
        }

        if (best == toRight)
        {
            return TaskbarEdge.Right;
        }

        return taskbar.Left <= monitor.Left + (monitor.Width / 2) ? TaskbarEdge.Left : TaskbarEdge.Right;
    }

    /// <summary>
    /// 映射成 AppBar 的 ABE_* 常量。面板永远横向贴着任务栏的"内边"伸展，
    /// 所以上下任务栏都用 ABE_LEFT（面板从左侧开始向右生长），
    /// 竖左任务栏用 ABE_TOP、竖右任务栏用 ABE_BOTTOM。
    /// 不能用 ToAppBarEdge(edge)：那会让面板贴着屏幕左边整条铺满。
    /// </summary>
    public static uint ToPanelAppBarEdge(TaskbarEdge edge) => edge switch
    {
        TaskbarEdge.Left => NativeMethods.ABE_TOP,
        TaskbarEdge.Right => NativeMethods.ABE_BOTTOM,
        _ => NativeMethods.ABE_LEFT,
    };

    /// <summary>把一个 <see cref="TaskbarEdge"/> 映射成 AppBar 的 ABE_* 常量。</summary>
    public static uint ToAppBarEdge(TaskbarEdge edge) => edge switch
    {
        TaskbarEdge.Left => NativeMethods.ABE_LEFT,
        TaskbarEdge.Top => NativeMethods.ABE_TOP,
        TaskbarEdge.Right => NativeMethods.ABE_RIGHT,
        TaskbarEdge.Bottom => NativeMethods.ABE_BOTTOM,
        _ => NativeMethods.ABE_LEFT,
    };
}
