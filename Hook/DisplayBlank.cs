using System.Runtime.InteropServices;
using Rectangle = System.Drawing.Rectangle;

// Paint only the exact virtual display bound to the USB session. This is an
// ordinary desktop window captured by the original encoder, not a new pipeline.
// It cannot draw on the secure desktop or force the tablet panel power state.
internal sealed class DisplayBlank : IDisposable
{
    private const string WindowClass = "TabletMonitorLockFix.PureBlack.0210";
    private static readonly WindowProc PaintProc = DefWindowProc;
    private static readonly IntPtr Module = GetModuleHandle(null);
    private bool classRegistered;
    private IntPtr window;
    internal int Revision { get; private set; }
    private Rectangle last;
    internal bool Visible => window != IntPtr.Zero;
    internal bool Show(string device)
    {
        if (!TryBounds(device, out var bounds)) { Hide(); return false; }
        if (window != IntPtr.Zero && bounds == last) return true;
        Hide();
        if (Visible) return false;
        try
        {
            // SS_BLACKRECT uses the current theme's window-frame color, not RGB 0.
            // A dedicated class uses the stock BLACK_BRUSH, independent of theme.
            EnsureClass();
            window = CreateWindowEx(0x08000080, WindowClass, "", 0x80000000,
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                IntPtr.Zero, IntPtr.Zero, Module, IntPtr.Zero);
            if (window == IntPtr.Zero)
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            if (!SetWindowPos(window, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010 | 0x0040))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            // RDW_INVALIDATE | RDW_ERASE | RDW_UPDATENOW: paint synchronously.
            if (!RedrawWindow(window, IntPtr.Zero, IntPtr.Zero, 0x0105))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            last = bounds;
            Revision++;
            TraceLog.Write("DISPLAY BLANK SHOWN: RGB=000000; " + device + " " + bounds);
            return true;
        }
        catch (Exception ex) { TraceLog.Write("DISPLAY BLANK FAILED: " + ex); Hide(); return false; }
    }
    internal void Hide()
    {
        if (window == IntPtr.Zero) return;
        if (!DestroyWindow(window))
        { TraceLog.Write("DISPLAY BLANK DESTROY FAILED: " + Marshal.GetLastWin32Error()); return; }
        window = IntPtr.Zero;
        TraceLog.Write("DISPLAY BLANK HIDDEN");
    }
    // Reassert topmost and paint before requesting a new DXGI pipeline. This
    // runs only on the ordinary desktop before display-off, not while suspended.
    internal bool RefreshPaint()
    {
        if (!Visible) return false;
        if (!SetWindowPos(window, new IntPtr(-1), last.X, last.Y, last.Width, last.Height, 0x0010 | 0x0040)) return false;
        if (!RedrawWindow(window, IntPtr.Zero, IntPtr.Zero, 0x0185)) return false;
        GdiFlush();
        return true;
    }
    private void EnsureClass()
    {
        if (classRegistered) return;
        var wc = new NativeClass { Size = (uint)Marshal.SizeOf<NativeClass>(),
            Proc = Marshal.GetFunctionPointerForDelegate(PaintProc), Instance = Module,
            Background = GetStockObject(4), Name = WindowClass };
        if (wc.Background == IntPtr.Zero || RegisterClassEx(ref wc) == 0)
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        classRegistered = true;
    }
    public void Dispose()
    {
        Hide();
        if (classRegistered && UnregisterClass(WindowClass, Module)) classRegistered = false;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeClass
    {
        internal uint Size, Style;
        internal IntPtr Proc;
        internal int ClassExtra, WindowExtra;
        internal IntPtr Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] internal string? Menu;
        [MarshalAs(UnmanagedType.LPWStr)] internal string Name;
        internal IntPtr SmallIcon;
    }
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wp, IntPtr lp);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref NativeClass cls);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UnregisterClass(string name, IntPtr instance);
    [DllImport("gdi32.dll")] private static extern IntPtr GetStockObject(int index);
    [DllImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GdiFlush();
    private static bool TryBounds(string device, out Rectangle bounds)
    {
        Rectangle found = Rectangle.Empty;
        int count = 0;
        var all = new List<Rectangle>();
        bool ok = EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr dc, ref NativeRect rect, IntPtr data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>(), Device = "" };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            var r = Rectangle.FromLTRB(info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom);
            all.Add(r);
            // Do not cover a primary or cloned/overlapping physical monitor.
            if (string.Equals(info.Device, device, StringComparison.OrdinalIgnoreCase) && (info.Flags & 1) == 0)
            { found = r; count++; }
            return true;
        }, IntPtr.Zero);
        bounds = found;
        return ok && count == 1 && found.Width > 0 && found.Height > 0 && all.Count(r => r.IntersectsWith(found)) == 1;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    { internal int Size; internal NativeRect Monitor, Work; internal uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Device; }
    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, ref NativeRect rect, IntPtr data);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RedrawWindow(IntPtr hwnd, IntPtr rect, IntPtr region, uint flags);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
