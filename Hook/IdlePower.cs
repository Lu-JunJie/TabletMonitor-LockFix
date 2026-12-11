using System.Runtime.InteropServices;

// UI-thread owned. Keep the system awake only while the original USB session is active.
// Never request DISPLAY_REQUIRED or change the user's power plan.
internal sealed class IdlePower : IDisposable
{
    private const uint Continuous = 0x80000000, SystemRequired = 1;
    private bool held;
    private long nextRead;
    private uint seconds;
    private static readonly Guid Video = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    internal void SetConnected(bool connected)
    {
        bool wanted = connected && Environment.GetEnvironmentVariable("TABLETMONITOR_LOCKFIX_ALLOW_SLEEP") != "1";
        if (wanted == held) return;
        if (SetThreadExecutionState(Continuous | (wanted ? SystemRequired : 0)) == 0)
        { TraceLog.Write("SYSTEM KEEP AWAKE REQUEST FAILED"); return; }
        held = wanted;
        TraceLog.Write(held ? "SYSTEM KEEP AWAKE ACTIVE (display idle allowed)" : "SYSTEM KEEP AWAKE RELEASED");
    }
    internal bool NearDisplayIdle()
    {
        long now = Environment.TickCount64;
        if (now >= nextRead)
        {
            nextRead = now + 2000;
            seconds = ReadTimeout();
        }
        if (seconds == 0) return false;
        var input = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref input)) return false;
        uint idle = unchecked(GetTickCount() - input.Time);
        ulong timeout = (ulong)seconds * 1000;
        // Pre-blank while DXGI still has a usable desktop. For very short timeouts,
        // use at most half the idle interval.
        ulong lead = Math.Min(5000UL, timeout / 2);
        return idle >= timeout - lead;
    }
    private static uint ReadTimeout()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var scheme) != 0 || scheme == IntPtr.Zero) return 0;
        try
        {
            if (!GetSystemPowerStatus(out var status) || status.ACLineStatus > 1) return 0;
            var group = Video; var setting = VideoIdle;
            uint value;
            uint result = status.ACLineStatus == 1
                ? PowerReadACValueIndex(IntPtr.Zero, scheme, ref group, ref setting, out value)
                : PowerReadDCValueIndex(IntPtr.Zero, scheme, ref group, ref setting, out value);
            return result == 0 ? value : 0;
        }
        finally { LocalFree(scheme); }
    }
    public void Dispose() => SetConnected(false);
    [StructLayout(LayoutKind.Sequential)] private struct LastInput { internal uint Size, Time; }
    [StructLayout(LayoutKind.Sequential)] private struct PowerStatus
    { internal byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; internal uint BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    [DllImport("kernel32.dll")] private static extern uint GetTickCount();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, IntPtr scheme, ref Guid subgroup, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, IntPtr scheme, ref Guid subgroup, ref Guid setting, out uint value);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr memory);
}
