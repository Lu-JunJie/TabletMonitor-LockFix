using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

// A hidden top-level HWND receives only this Windows session's WTS notifications.
// No desktop switching, capture, input injection or native method patching.
internal sealed class SessionMonitor : IDisposable
{
    private const int WmWtsSessionChange = 0x02B1, WtsLock = 7, WtsUnlock = 8;
    private const int WmPowerBroadcast = 0x0218, PbtPowerSettingChange = 0x8013;
    private const int PbtSuspend = 4, PbtResumeSuspend = 7, PbtResumeAutomatic = 18;
    private static readonly Guid SessionDisplay = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    private static readonly Guid ConsoleDisplay = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
    private IntPtr displayNotification;
    private readonly IdlePower idlePower = new();
    private readonly DisplayBlank blank = new();
    private object? blankSession;
    private string? blankDevice;
    private Action? requestKeyFrame;
    private Action? refreshPipeline;
    private int blankRevision;
    private bool pipelineRefreshIssued;
    private bool blankUnavailable;
    private bool blankRequested;
    private long blankRequestDue;
    private int blankRequestCount;
    private volatile bool displayOff, suspended;
    private long displayGraceUntil;
    private bool Blocked => locked || displayOff || suspended;
    private bool DisplayTransition => displayOff || suspended || Environment.TickCount64 < Interlocked.Read(ref displayGraceUntil);
    private const int MaxAttempts = 3;
    private readonly Application app;
    private readonly HostAdapter host;
    private readonly DispatcherTimer timer;
    private HwndSource? window;
    private bool registered, stopped, inFlight;
    private volatile bool locked;
    private CaptureGuard? captureGuard;
    private object? rejectedSession;
    private int generation, attempts;
    private long due, deadline;
    private HostAdapter.Target? target;
    private object? targetModel;
    private string? lastProbe;

    internal SessionMonitor(Application app, HostAdapter host)
    {
        this.app = app; this.host = host;
        timer = new DispatcherTimer(DispatcherPriority.Background, app.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += Tick;
    }
    internal void Start()
    {
        app.Dispatcher.VerifyAccess();
        try
        {
            window = new HwndSource(new HwndSourceParameters("TabletMonitorLockFix.SessionMonitor")
            { WindowStyle = unchecked((int)0x80000000), Width = 0, Height = 0 });
            window.AddHook(WndProc);
            if (!WTSRegisterSessionNotification(window.Handle, 0))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            registered = true;
            var setting = SessionDisplay;
            displayNotification = RegisterPowerSettingNotification(window.Handle, ref setting, 0);
            if (displayNotification == IntPtr.Zero)
            {
                setting = ConsoleDisplay;
                displayNotification = RegisterPowerSettingNotification(window.Handle, ref setting, 0);
            }
            TraceLog.Write(displayNotification == IntPtr.Zero ? "DISPLAY NOTIFICATION UNAVAILABLE" : "DISPLAY NOTIFICATION ACTIVE: " + setting);
            app.Exit += OnExit;
            app.Dispatcher.ShutdownStarted += OnShutdown;
            timer.Start();
            TraceLog.Write("MONITOR ACTIVE; WTS current session; USB capture guard + recovery");
        }
        catch { Dispose(); throw; }
    }
    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (stopped) return IntPtr.Zero;
        try
        {
            if (msg == WmWtsSessionChange)
            {
                if (wParam.ToInt64() == WtsLock) ChangeState(true, displayOff, suspended, "SESSION LOCK");
                else if (wParam.ToInt64() == WtsUnlock) ChangeState(false, displayOff, suspended, "SESSION UNLOCK");
            }
            else if (msg == WmPowerBroadcast)
            {
                switch (wParam.ToInt64())
                {
                    case PbtSuspend: ChangeState(locked, displayOff, true, "SYSTEM SUSPEND"); break;
                    case PbtResumeAutomatic:
                    case PbtResumeSuspend: ChangeState(locked, displayOff, false, "SYSTEM RESUME"); break;
                    case PbtPowerSettingChange when lParam != IntPtr.Zero:
                        var setting = Marshal.PtrToStructure<Guid>(lParam);
                        if ((setting == SessionDisplay || setting == ConsoleDisplay) && Marshal.ReadInt32(lParam, 16) >= 4)
                        {
                            int state = Marshal.ReadInt32(lParam, 20);
                            if (state is 0 or 1 or 2)
                                ChangeState(locked, state == 0, suspended, "DISPLAY STATE " + state);
                        }
                        break;
                }
            }
        }
        catch (Exception ex) { TraceLog.Write("SESSION/POWER EVENT FAILED: " + ex); Clear("event error"); }
        return IntPtr.Zero;
    }
    private void ChangeState(bool nextLocked, bool nextOff, bool nextSuspended, string reason)
    {
        if (locked == nextLocked && displayOff == nextOff && suspended == nextSuspended) return;
        bool wasBlocked = Blocked;
        if (displayOff != nextOff || suspended != nextSuspended)
            Interlocked.Exchange(ref displayGraceUntil, Environment.TickCount64 + 10000);
        locked = nextLocked; displayOff = nextOff; suspended = nextSuspended;
        TraceLog.Write(reason + "; blocked=" + Blocked);
        RefreshBlank();
        if (!wasBlocked && Blocked)
        {
            captureGuard?.OnLock();
            generation++;
            var vm = host.GetModel(app);
            var snapshot = vm == null ? null : host.Capture(vm);
            // A second interruption during recovery must not discard the pending target.
            if (snapshot != null) { target = snapshot; targetModel = vm; }
            else if (targetModel != vm) Clear("controller changed");
            TraceLog.Write(target == null ? "NO CONNECTED USB TARGET" : "USB TARGET RECORDED");
        }
        else if (wasBlocked && !Blocked)
        {
            captureGuard?.OnUnlock();
            if (target == null) return;
            attempts = 0;
            due = Environment.TickCount64 + 100;
            deadline = Environment.TickCount64 + 180000;
            lastProbe = null;
            timer.Stop(); timer.Start();
        }
    }
    private void RefreshBlank()
    {
        var vm = host.GetModel(app);
        var current = vm == null ? null : host.GetConnectedUsbSession(vm);
        idlePower.SetConnected(current != null);
        if (!ReferenceEquals(current, blankSession))
        {
            blank.Hide(); blankSession = current; blankDevice = null;
            requestKeyFrame = null; refreshPipeline = null; blankUnavailable = false;
            blankRequested = false; blankRequestCount = 0; pipelineRefreshIssued = false;
        }
        if (current == null || blankUnavailable || Environment.GetEnvironmentVariable("TABLETMONITOR_LOCKFIX_NO_BLANK") == "1") return;
        if (blankDevice == null)
        {
            try
            {
                const System.Reflection.BindingFlags f = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                var st = current.GetType().GetField("_streamer", f)?.GetValue(current);
                if (st == null) return;
                if (st.GetType().FullName != "TabletMonitor.Streaming.ScreenStreamer") throw new InvalidOperationException("Streamer mismatch");
                var field = st.GetType().GetField("_gdiName", f);
                var method = st.GetType().GetMethod("RequestKeyFrame", f, null, Type.EmptyTypes, null);
                if (field?.FieldType != typeof(string) || method?.ReturnType != typeof(void)) throw new InvalidOperationException("Blank contract mismatch");
                blankDevice = (string?)field.GetValue(st) ?? throw new InvalidOperationException("Display name missing");
                requestKeyFrame = (Action)method.CreateDelegate(typeof(Action), st);
                // Host v0.2.3 RunPipeline observes _settingsChanged and returns
                // to its own worker loop, which recreates DXGI and the encoder.
                // Do not call RunPipeline on this UI thread or change settings.
                var changed = st.GetType().GetField("_settingsChanged", f);
                if (changed?.FieldType == typeof(bool) && !changed.IsInitOnly)
                    refreshPipeline = () => changed.SetValue(st, true);
                else TraceLog.Write("DISPLAY BLANK PIPELINE REFRESH UNAVAILABLE");
            }
            catch (Exception ex) { blankUnavailable = true; TraceLog.Write("DISPLAY BLANK UNAVAILABLE: " + ex); return; }
        }
        bool desktop = DesktopGate.IsDefault();
        bool want = Blocked || !desktop || idlePower.NearDisplayIdle();
        if (want)
        {
            // Keep the existing cover through the secure desktop; never create a
            // window there. Pre-blank is needed because DXGI may stop at display-off.
            if (desktop && !suspended)
            {
                bool wasVisible = blank.Visible;
                if (blank.Show(blankDevice))
                {
                    if (!wasVisible || !blankRequested || blankRevision != blank.Revision)
                    {
                        blankRequested = true; blankRequestCount = 0;
                        blankRevision = blank.Revision; pipelineRefreshIssued = false;
                        blankRequestDue = Environment.TickCount64 + 300;
                    }
                    // Every new cover gets its own capture refresh. A keyframe
                    // request alone can encode the last cached DXGI texture.
                    if (!Blocked && blankRequestCount < 8 && Environment.TickCount64 >= blankRequestDue)
                    {
                        if (!pipelineRefreshIssued)
                        {
                            if (blank.RefreshPaint())
                            {
                                refreshPipeline?.Invoke();
                                TraceLog.Write(refreshPipeline != null ? "DISPLAY BLANK PIPELINE REFRESH REQUEST" : "DISPLAY BLANK PIPELINE REFRESH FALLBACK");
                            }
                            else TraceLog.Write("DISPLAY BLANK REPAINT FAILED");
                            pipelineRefreshIssued = true;
                        }
                        requestKeyFrame?.Invoke();
                        blankRequestCount++;
                        blankRequestDue = Environment.TickCount64 + 400;
                        TraceLog.Write("DISPLAY BLANK KEYFRAME REQUEST " + blankRequestCount);
                    }
                }
            }
        }
        else if (blank.Visible)
        {
            blank.Hide();
            if (!blank.Visible)
            {
                blankRequested = false; blankRequestCount = 0; pipelineRefreshIssued = false;
                requestKeyFrame?.Invoke();
            }
        }
    }
    private void RefreshGuard()
    {
        var vm = host.GetModel(app);
        var current = vm == null ? null : host.GetConnectedUsbSession(vm);
        if (captureGuard != null && !ReferenceEquals(captureGuard.Session, current))
        { captureGuard.Dispose(); captureGuard = null; }
        if (!ReferenceEquals(rejectedSession, current)) rejectedSession = null;
        if (current != null && captureGuard == null && rejectedSession == null && !Blocked && DesktopGate.IsDefault())
        {
            try { captureGuard = new CaptureGuard(current, () => Blocked, () => DisplayTransition); }
            catch (Exception ex) { rejectedSession = current; TraceLog.Write("CAPTURE GUARD UNAVAILABLE; reconnect fallback only: " + ex); }
        }
        captureGuard?.CheckRecovery();
    }
    private async void Tick(object? sender, EventArgs e)
    {
        if (stopped) return;
        try { RefreshGuard(); RefreshBlank(); }
        catch (Exception ex) { TraceLog.Write("CAPTURE GUARD CHECK FAILED: " + ex); }
        if (Blocked || target == null || inFlight || Environment.TickCount64 < due) return;
        try
        {
            if (Environment.TickCount64 >= deadline) { Clear("recovery deadline"); return; }
            // Independently require the normal interactive desktop; never initiate a connection on the password screen.
            if (!DesktopGate.IsDefault()) { Report("desktop-not-ready"); return; }
            var vm = host.GetModel(app);
            if (vm == null || !ReferenceEquals(vm, targetModel)) { Clear("controller gone or replaced"); return; }
            var current = target;
            var status = host.Probe(vm, current, out var device);
            if (status == "connected" && captureGuard?.NeedsRecovery == true)
            { Report("waiting-for-capture-recovery"); return; }
            Report(status);
            if (status == "connected" && DisplayTransition) return;
            if (status is "connected" or "suppressed" or "other-device-active") { Clear(status); return; }
            if (status != "ready" || device == null) return;
            if (attempts >= MaxAttempts) { Clear("attempt limit"); return; }
            int cycle = generation;
            attempts++;
            inFlight = true;
            TraceLog.Write($"RECOVERY ATTEMPT {attempts}/{MaxAttempts}");
            try { await host.ConnectAsync(vm, device); }
            catch (Exception ex) { TraceLog.Write("CONNECT TASK FAILED: " + ex); }
            finally { inFlight = false; }
            if (stopped || cycle != generation || Blocked || target == null) return;
            status = host.Probe(vm, current, out _);
            TraceLog.Write("RECOVERY RESULT: " + status);
            if (status is "connected" or "suppressed" or "other-device-active") Clear(status);
            else if (attempts >= MaxAttempts) Clear("attempt limit");
            else due = Environment.TickCount64 + 500;
        }
        catch (Exception ex) { TraceLog.Write("RECOVERY FAILED: " + ex); Clear("unexpected error"); }
    }
    private void Report(string status)
    {
        if (status == lastProbe) return;
        lastProbe = status; TraceLog.Write("RECOVERY STATE: " + status);
    }
    private void Clear(string reason)
    {
        if (target != null) TraceLog.Write("RECOVERY END: " + reason);
        target = null; targetModel = null; attempts = 0; lastProbe = null;
    }
    private void OnExit(object? sender, ExitEventArgs e) => Dispose();
    private void OnShutdown(object? sender, EventArgs e) => Dispose();
    public void Dispose()
    {
        if (stopped) return;
        stopped = true; generation++;
        Clear("shutdown");
        timer.Stop(); timer.Tick -= Tick;
        captureGuard?.Dispose(); captureGuard = null; rejectedSession = null;
        blank.Dispose(); idlePower.Dispose();
        app.Exit -= OnExit; app.Dispatcher.ShutdownStarted -= OnShutdown;
        if (window != null)
        {
            if (displayNotification != IntPtr.Zero) UnregisterPowerSettingNotification(displayNotification);
            if (registered) WTSUnRegisterSessionNotification(window.Handle);
            window.RemoveHook(WndProc); window.Dispose(); window = null;
        }
        TraceLog.Write("MONITOR STOPPED");
    }
    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr recipient, ref Guid setting, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSRegisterSessionNotification(IntPtr hwnd, uint flags);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr hwnd);
}
