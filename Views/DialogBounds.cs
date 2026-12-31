using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace GHPC_Mod_Manager.Views;

/// <summary>按弹窗所在显示器的工作区限制尺寸，保留任务栏和操作按钮。</summary>
internal static class DialogBounds
{
    internal static void Attach(Window window) => window.SourceInitialized += OnSourceInitialized;

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        var window = (Window)sender!;
        var min = new Size(window.MinWidth, window.MinHeight);
        var max = new Size(window.MaxWidth, window.MaxHeight);
        bool autoHeight = window.SizeToContent == SizeToContent.Height;

        void Fit(Window target)
        {
            var area = SystemParameters.WorkArea.Size;
            if (TryGetMonitor(new WindowInteropHelper(target).Handle, out var monitor))
            {
                // Win32 使用物理像素，WPF 布局使用设备无关单位。
                var dpi = VisualTreeHelper.GetDpi(target);
                area = new Size(monitor.Work.Width / dpi.DpiScaleX, monitor.Work.Height / dpi.DpiScaleY);
            }

            var width = Math.Floor(area.Width * 0.95);
            var height = Math.Floor(area.Height * 0.95);
            window.MinWidth = Math.Min(min.Width, width);
            window.MinHeight = Math.Min(min.Height, height);
            if (autoHeight)
            {
                window.MaxWidth = Math.Min(max.Width, width);
                window.MaxHeight = Math.Min(max.Height, height);
                // SizeToContent 可能用无限高度测量内容，给正文所在的布局显式设置上限。
                if (window.Content is FrameworkElement root)
                    root.MaxHeight = Math.Max(0, window.MaxHeight - root.Margin.Top - root.Margin.Bottom);
            }
            else if (window.WindowState == WindowState.Normal)
            {
                // 可调整大小的窗口只缩小初始尺寸，不限制最大化。
                if (window.Width > width) window.Width = width;
                if (window.Height > height) window.Height = height;
            }
        }

        var initialTarget = window.WindowStartupLocation == WindowStartupLocation.CenterOwner && window.Owner is { IsLoaded: true } owner
            ? owner : window;
        Fit(initialTarget);
        if (!autoHeight)
            HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(AdjustMaximizedBounds);
        window.Loaded += (_, _) =>
        {
            Fit(window);
            KeepOnScreen(window);
        };
        window.DpiChanged += (_, _) => window.Dispatcher.InvokeAsync(() =>
        {
            if (!window.IsLoaded) return;
            Fit(window);
            KeepOnScreen(window);
        });
        if (autoHeight)
        {
            // 保存失败等动态提示可能在窗口居中后增加高度。
            window.SizeChanged += (_, _) =>
            {
                if (window.IsLoaded) KeepOnScreen(window);
            };
        }
    }

    private static void KeepOnScreen(Window window)
    {
        if (window.WindowState != WindowState.Normal) return;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!TryGetMonitor(hwnd, out var monitor) || !GetWindowRect(hwnd, out var rect)) return;
        var work = monitor.Work;
        int x = Math.Clamp(rect.Left, work.Left, Math.Max(work.Left, work.Right - rect.Width));
        int y = Math.Clamp(rect.Top, work.Top, Math.Max(work.Top, work.Bottom - rect.Height));
        if (x != rect.Left || y != rect.Top)
        {
            const uint noSize = 0x0001, noZOrder = 0x0004, noActivate = 0x0010;
            SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, noSize | noZOrder | noActivate);
        }
    }

    private static IntPtr AdjustMaximizedBounds(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmGetMinMaxInfo = 0x0024;
        if (msg == wmGetMinMaxInfo && TryGetMonitor(hwnd, out var monitor))
        {
            var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            info.MaxPosition = new(monitor.Work.Left - monitor.Bounds.Left, monitor.Work.Top - monitor.Bounds.Top);
            info.MaxSize = new(monitor.Work.Width, monitor.Work.Height);
            Marshal.StructureToPtr(info, lParam, false);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static bool TryGetMonitor(IntPtr hwnd, out MonitorInfo info)
    {
        const uint nearest = 2;
        info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return hwnd != IntPtr.Zero && GetMonitorInfo(MonitorFromWindow(hwnd, nearest), ref info);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PixelRect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public PixelRect Bounds, Work;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public System.Drawing.Point Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out PixelRect rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}
