using System.IO;

internal static class TraceLog
{
    // 串行化多个线程的写入，降低日志交错概率。
    private static readonly object Gate = new();
    internal static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TabletMonitorLockFix");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, "LockFix.log");
                if (File.Exists(path) && new FileInfo(path).Length > 2 * 1024 * 1024)
                    File.Move(path, Path.Combine(dir, "LockFix.previous.log"), true);
                File.AppendAllText(path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} PID={Environment.ProcessId} {text}{Environment.NewLine}");
            }
        }
        catch { /* 日志写入失败不应阻止宿主启动。 */ }
    }
}
