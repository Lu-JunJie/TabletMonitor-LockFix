using System.Runtime.InteropServices;
using System.Text;

internal static class DesktopGate
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("user32.dll", EntryPoint = "GetUserObjectInformationW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder data, uint length, out uint needed);
    /// <summary>仅在确认输入桌面名为 Default 时返回 true；无法查询时保守拒绝。</summary>
    internal static bool IsDefault()
    {
        // 最小查询权限；不请求截图、切换桌面或注入输入权限。
        IntPtr d = OpenInputDesktop(0, false, 0x0001); // DESKTOP_READOBJECTS
        if (d == IntPtr.Zero) return false;
        try
        {
            var name = new StringBuilder(256);
            return GetUserObjectInformation(d, 2, name, 512, out _) &&
                string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        }
        // 无论查询成功与否，都释放本次打开的桌面句柄。
        finally { CloseDesktop(d); }
    }
}

