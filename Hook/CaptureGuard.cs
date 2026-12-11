using System.Reflection;

// Version-bound adapter. No native patching, new capture implementation or worker thread.
// After the known lock error, the original worker can re-enter the host's own pipeline
// directly, after the normal desktop returns. This bypasses the outer retry delay.
internal sealed class CaptureGuard : IDisposable
{
    private readonly object streamer;
    private readonly FieldInfo errorField, runningField;
    private readonly FieldInfo? workerField;
    private readonly Action? runPipeline;
    private readonly EventInfo sizeEvent, frameEvent;
    private readonly Action<Exception> original, wrapper;
    private readonly Action<int,int> sizeHandler;
    private readonly Delegate frameHandler;
    private readonly Func<bool> isLocked, displayTransition;
    private readonly object gate = new();
    private volatile bool retired;
    private Exception? deferred;
    private long resumeAt;
    private bool waiting, failed;
    internal bool NeedsRecovery { get { lock (gate) return deferred != null || failed; } }
    internal object Session { get; }

    internal CaptureGuard(object session, Func<bool> isLocked, Func<bool> displayTransition)
    {
        Session = session; this.isLocked = isLocked; this.displayTransition = displayTransition;
        const BindingFlags f = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var sf = session.GetType().GetField("_streamer", f) ?? throw new MissingFieldException("_streamer");
        streamer = sf.GetValue(session) ?? throw new InvalidOperationException("Streamer not ready");
        var t = streamer.GetType();
        if (t.FullName != "TabletMonitor.Streaming.ScreenStreamer") throw new InvalidOperationException("Streamer type mismatch");
        errorField = t.GetField("Error", f) ?? throw new MissingFieldException("Error");
        runningField = t.GetField("_running", f) ?? throw new MissingFieldException("_running");
        sizeEvent = t.GetEvent("VideoSizeChanged", f) ?? throw new MissingMemberException("VideoSizeChanged");
        if (errorField.FieldType != typeof(Action<Exception>) || runningField.FieldType != typeof(bool) || sizeEvent.EventHandlerType != typeof(Action<int,int>))
            throw new InvalidOperationException("Capture contract mismatch");
        original = errorField.GetValue(streamer) as Action<Exception> ?? throw new InvalidOperationException("Error subscriber missing");
        if (original.GetInvocationList().Length != 1) throw new InvalidOperationException("Unexpected Error subscribers");
        frameEvent = t.GetEvent("FrameEncoded", f) ?? throw new MissingMemberException("FrameEncoded");
        var frameType = frameEvent.EventHandlerType ?? throw new InvalidOperationException("Frame handler missing");
        if (!frameType.IsGenericType || frameType.GetGenericTypeDefinition() != typeof(Action<>) ||
            frameType.GenericTypeArguments[0].FullName != "TabletMonitor.Streaming.EncodedFrame")
            throw new InvalidOperationException("Frame contract mismatch");
        var frameMethod = typeof(CaptureGuard).GetMethod(nameof(OnFrame), f)!.MakeGenericMethod(frameType.GenericTypeArguments[0]);
        frameHandler = frameMethod.CreateDelegate(frameType, this);
        // Optional fast path. Failure to bind must not disable the proven 0.2.5 guard.
        try
        {
            if (Environment.GetEnvironmentVariable("TABLETMONITOR_LOCKFIX_LEGACY_RESUME") != "1")
            {
                workerField = t.GetField("_thread", f);
                var method = t.GetMethod("RunPipeline", f, null, Type.EmptyTypes, null);
                if (workerField?.FieldType != typeof(Thread) || method == null || method.IsStatic ||
                    method.ReturnType != typeof(void) || method.DeclaringType != t || method.ContainsGenericParameters)
                    throw new InvalidOperationException("Fast resume contract mismatch");
                runPipeline = (Action)method.CreateDelegate(typeof(Action), streamer);
            }
        }
        catch (Exception ex) { TraceLog.Write("FAST RESUME BIND FAILED; legacy guard retained: " + ex); }
        wrapper = OnError; sizeHandler = OnSize;
        sizeEvent.AddEventHandler(streamer, sizeHandler);
        try
        {
            frameEvent.AddEventHandler(streamer, frameHandler);
            if (!Equals(errorField.GetValue(streamer), original)) throw new InvalidOperationException("Error subscriber changed");
            errorField.SetValue(streamer, wrapper);
        }
        catch { frameEvent.RemoveEventHandler(streamer, frameHandler); sizeEvent.RemoveEventHandler(streamer, sizeHandler); throw; }
        TraceLog.Write("CAPTURE GUARD ACTIVE; resume=" + (runPipeline != null ? "fast" : "legacy"));
    }

    private bool Running() => !retired && (bool)runningField.GetValue(streamer)!;
    private static bool IsDesktopDenied(Exception ex) =>
        ex.GetType().FullName == "SharpGen.Runtime.SharpGenException" &&
        (ex.HResult == unchecked((int)0x80070005) || ex.Message.Contains("0x80070005", StringComparison.OrdinalIgnoreCase)) &&
        (ex.StackTrace?.Contains("DuplicateOutput", StringComparison.Ordinal) ?? false);

    // Only DXGI capture failures during a known display/power interruption.
    private bool CanHold(Exception ex) =>
        (isLocked() && IsDesktopDenied(ex)) ||
        (displayTransition() && ex.GetType().FullName == "SharpGen.Runtime.SharpGenException" &&
         (ex.HResult == unchecked((int)0x887A0026) || // DXGI_ERROR_ACCESS_LOST
          ex.HResult == unchecked((int)0x887A0022) || // DXGI_ERROR_NOT_CURRENTLY_AVAILABLE
          ex.HResult == unchecked((int)0x887A0028) || // DXGI_ERROR_SESSION_DISCONNECTED
          IsDesktopDenied(ex)) &&
         (ex.StackTrace?.Contains("DuplicateOutput", StringComparison.Ordinal) == true ||
          ex.StackTrace?.Contains("AcquireNextFrame", StringComparison.Ordinal) == true));

    private bool MayContinue()
    {
        if (!Running()) return false;
        lock (gate) return !failed;
    }

    private bool HoldUntilDesktop(Exception ex, bool fast)
    {
        lock (gate)
        {
            if (failed || retired) return false;
            deferred = ex; waiting = true; resumeAt = 0;
        }
        TraceLog.Write("CAPTURE HOLD: desktop/display capture unavailable; original worker waiting");
        // WTS unlock pulses this monitor. The timed wait also covers a missed pulse,
        // host disposal and a desktop that becomes accessible slightly after WTS unlock.
        while (MayContinue())
        {
            if (!isLocked() && DesktopGate.IsDefault())
            {
                lock (gate)
                {
                    if (failed || retired) return false;
                    if (isLocked()) continue;
                    waiting = false; resumeAt = Environment.TickCount64;
                }
                TraceLog.Write("CAPTURE RELEASE: ordinary desktop ready; mode=" + (fast ? "fast" : "legacy"));
                return true;
            }
            lock (gate) Monitor.Wait(gate, isLocked() ? 50 : 10);
        }
        return false;
    }

    private void OnError(Exception ex)
    {
        // Limit interception to known capture errors during lock/display transitions. Never intercept transport errors.
        if (retired || !CanHold(ex) || Thread.CurrentThread.Name != "ScreenStreamer")
        { original(ex); return; }
        try
        {
            bool fast = runPipeline != null && workerField != null &&
                ReferenceEquals(workerField.GetValue(streamer), Thread.CurrentThread);
            if (!HoldUntilDesktop(ex, fast) || !MayContinue()) return;
            if (!fast) return; // legacy path: host will perform its own 600 ms retry delay

            // A rapid re-lock can occur between release and dispatch. Recheck before
            // the first fast call. No desktop permissions or security settings change.
            while (MayContinue() && (isLocked() || !DesktopGate.IsDefault()))
                if (!HoldUntilDesktop(ex, true)) return;
            if (!MayContinue()) return;
            TraceLog.Write("FAST RESUME ENTER; original worker; no outer retry delay");
            RunRecoveredWorker(runPipeline!);
        }
        catch (Exception failure)
        {
            TraceLog.Write("CAPTURE HOLD FAILED: " + failure);
            ForwardOnce(failure, "guard failure");
        }
    }

    // Runs on the already-existing ScreenStreamer thread, inside its Error callback.
    // The failed RunPipeline stack has fully unwound before the host invokes Error.
    // Keep driving the same host pipeline until teardown: returning after just one
    // successful pipeline would reintroduce the outer sleep on mode changes and
    // leave the outer loop's failure counter at three. No recursion or parallel GPU use.
    private void RunRecoveredWorker(Action pipeline)
    {
        int consecutive = 0;
        while (MayContinue())
        {
            try
            {
                pipeline();
                consecutive = 0;
            }
            catch (Exception error)
            {
                if (!MayContinue()) return;
                consecutive++;
                TraceLog.Write($"FAST PIPELINE ERROR count={consecutive}: {error}");
                if (consecutive >= 3)
                {
                    if (CanHold(error))
                    {
                        // Subsequent locks use the same three-failure policy as the
                        // original host, then immediately resume after a verified unlock.
                        if (!HoldUntilDesktop(error, true)) return;
                        while (MayContinue() && (isLocked() || !DesktopGate.IsDefault()))
                            if (!HoldUntilDesktop(error, true)) return;
                        if (!MayContinue()) return;
                        consecutive = 0;
                        TraceLog.Write("FAST RESUME ENTER; original worker; no outer retry delay");
                        continue;
                    }
                    ForwardOnce(error, "pipeline failure threshold");
                    return;
                }
                // Ordinary retries still back off, as in the host. Check disposal
                // during the wait rather than sleeping unconditionally on teardown.
                long retryAt = Environment.TickCount64 + 200 * consecutive;
                while (MayContinue() && Environment.TickCount64 < retryAt)
                    Thread.Sleep((int)Math.Min(25, Math.Max(1, retryAt - Environment.TickCount64)));
            }
        }
    }

    private void ForwardOnce(Exception error, string reason)
    {
        lock (gate)
        {
            if (failed || retired) return;
            deferred = null; waiting = false; resumeAt = 0; failed = true;
            Monitor.PulseAll(gate);
        }
        if (Running())
        {
            TraceLog.Write("CAPTURE FORWARD ERROR: " + reason);
            original(error);
        }
    }

    private void OnSize(int width, int height)
    {
        long elapsed;
        lock (gate)
        {
            if (deferred == null || waiting || retired || isLocked()) return;
            elapsed = resumeAt == 0 ? -1 : Environment.TickCount64 - resumeAt;
        }
        TraceLog.Write($"CAPTURE PIPELINE READY: {width}x{height}; release_to_ready_ms={elapsed}");
    }

    private void OnFrame<T>(T frame)
    {
        long elapsed;
        lock (gate)
        {
            if (deferred == null || waiting || retired || isLocked()) return;
            elapsed = resumeAt == 0 ? -1 : Environment.TickCount64 - resumeAt;
            deferred = null; resumeAt = 0;
        }
        TraceLog.Write($"CAPTURE FRAME RESUMED; original session retained; release_to_frame_ms={elapsed}");
    }

    internal void OnLock()
    {
        lock (gate) { resumeAt = 0; Monitor.PulseAll(gate); }
    }

    internal void OnUnlock()
    {
        lock (gate) Monitor.PulseAll(gate);
    }

    // The host only raises Error at failure #3, not on every later failure.
    // If its retry never recreates the pipeline, replay the deferred original error.
    internal void CheckRecovery()
    {
        Exception? error = null;
        if (retired || isLocked() || !NeedsRecovery || !DesktopGate.IsDefault()) return;
        lock (gate)
        {
            if (deferred == null || waiting) return;
            if (resumeAt == 0) resumeAt = Environment.TickCount64;
            if (Environment.TickCount64 - resumeAt >= 5000)
            { error = deferred; deferred = null; resumeAt = 0; failed = true; Monitor.PulseAll(gate); }
        }
        if (error != null && Running())
        {
            TraceLog.Write("CAPTURE RECOVERY TIMEOUT; forwarding original error");
            original(error);
        }
    }

    public void Dispose()
    {
        if (retired) return;
        retired = true;
        lock (gate) Monitor.PulseAll(gate);
        try
        {
            if (Equals(errorField.GetValue(streamer), wrapper)) errorField.SetValue(streamer, original);
            sizeEvent.RemoveEventHandler(streamer, sizeHandler);
            frameEvent.RemoveEventHandler(streamer, frameHandler);
        }
        catch (Exception ex) { TraceLog.Write("CAPTURE GUARD CLEANUP FAILED: " + ex); }
        TraceLog.Write("CAPTURE GUARD REMOVED");
    }
}
