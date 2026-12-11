using System.Collections;
using System.Reflection;
using System.Windows;

// Strict binding to the v0.2.3 source contract. All object access is on the WPF UI thread.
internal sealed class HostAdapter
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private readonly Type appType, vmType, deviceType;
    private readonly FieldInfo controller, viewModel, disposed, connecting, session, suppressed;
    private readonly PropertyInfo active, connected, devices, needsSetup, installing, updating, pending;
    private readonly PropertyInfo id, serial, transport, state, lastSeen;
    private readonly MethodInfo connect;

    internal sealed record Target(string Id, string Serial);
    internal HostAdapter(Assembly entry)
    {
        appType = entry.GetType("TabletMonitor.App", true)!;
        var ct = entry.GetType("TabletMonitor.UI.AppController", true)!;
        vmType = entry.GetType("TabletMonitor.UI.MainViewModel", true)!;
        deviceType = entry.GetType("TabletMonitor.UI.DeviceViewModel", true)!;
        controller = Field(appType, "_controller", ct);
        viewModel = Field(ct, "_viewModel", vmType);
        disposed = Field(ct, "_disposed", typeof(bool));
        connecting = Field(vmType, "_connecting", typeof(bool));
        session = Field(vmType, "_session", entry.GetType("TabletMonitor.Core.TabletSession", false));
        suppressed = Field(vmType, "_autoConnectSuppressed", typeof(HashSet<string>));
        active = Prop(vmType, "ActiveDevice", deviceType);
        connected = Prop(vmType, "IsConnected", typeof(bool));
        devices = Prop(vmType, "Devices", typeof(System.Collections.ObjectModel.ObservableCollection<>).MakeGenericType(deviceType));
        needsSetup = Prop(vmType, "NeedsSetup", typeof(bool));
        installing = Prop(vmType, "IsInstalling", typeof(bool));
        updating = Prop(vmType, "IsUpdating", typeof(bool));
        pending = Prop(vmType, "PendingRequestName", typeof(string));
        id = Prop(deviceType, "Id", typeof(string));
        serial = Prop(deviceType, "UsbSerial", typeof(string));
        transport = Prop(deviceType, "Transport", entry.GetType("TabletMonitor.UI.Transport", true));
        state = Prop(deviceType, "State", entry.GetType("TabletMonitor.UI.DeviceState", true));
        lastSeen = Prop(deviceType, "LastSeen", typeof(DateTime));
        connect = vmType.GetMethod("ConnectAsync", Flags, null, new[] { deviceType }, null)
            ?? throw new MissingMethodException(vmType.FullName, "ConnectAsync");
        if (connect.ReturnType != typeof(Task)) throw new InvalidOperationException("ConnectAsync return type changed");
        TraceLog.Write("HOST CONTRACT OK; reflection only, no Harmony");
    }
    private static FieldInfo Field(Type t, string name, Type? expected)
    {
        var f = t.GetField(name, Flags) ?? throw new MissingFieldException(t.FullName, name);
        if (expected != null && f.FieldType != expected) throw new InvalidOperationException("Field type changed: " + name);
        return f;
    }
    private static PropertyInfo Prop(Type t, string name, Type? expected)
    {
        var p = t.GetProperty(name, Flags) ?? throw new MissingMemberException(t.FullName, name);
        if (expected != null && p.PropertyType != expected) throw new InvalidOperationException("Property type changed: " + name);
        if (p.GetMethod == null || p.GetIndexParameters().Length != 0) throw new InvalidOperationException("Unreadable property: " + name);
        return p;
    }
    internal object? GetModel(Application app)
    {
        app.Dispatcher.VerifyAccess();
        if (!appType.IsInstanceOfType(app)) return null;
        var c = controller.GetValue(app);
        return c == null || (bool)disposed.GetValue(c)! ? null : viewModel.GetValue(c);
    }
    private static bool Flag(PropertyInfo p, object vm) => (bool)p.GetValue(vm)!;
    private bool Usb(object d) => deviceType.IsInstanceOfType(d) && transport.GetValue(d)?.ToString() == "Usb";
    private bool Matches(object d, Target t) => Usb(d) && (string?)id.GetValue(d) == t.Id && (string?)serial.GetValue(d) == t.Serial;
    internal Target? Capture(object vm)
    {
        var d = active.GetValue(vm);
        if (!Flag(connected, vm) || d == null || !Usb(d) || state.GetValue(d)?.ToString() != "Connected") return null;
        var i = (string?)id.GetValue(d); var s = (string?)serial.GetValue(d);
        if (string.IsNullOrWhiteSpace(i) || string.IsNullOrWhiteSpace(s)) return null;
        var t = new Target(i, s);
        return IsSuppressed(vm, t) ? null : t;
    }
    internal bool IsSuppressed(object vm, Target target) => ((HashSet<string>)suppressed.GetValue(vm)!).Contains(target.Id);
    internal string Probe(object vm, Target target, out object? candidate)
    {
        candidate = null;
        if (IsSuppressed(vm, target)) return "suppressed";
        var a = active.GetValue(vm);
        if (a != null && !Matches(a, target)) return "other-device-active";
        if (a != null && Flag(connected, vm)) return "connected";
        if (a != null || (bool)connecting.GetValue(vm)! || session.GetValue(vm) != null) return "busy";
        if (Flag(needsSetup, vm) || Flag(installing, vm) || Flag(updating, vm) || !string.IsNullOrEmpty((string?)pending.GetValue(vm))) return "host-not-ready";
        var matches = ((IEnumerable)devices.GetValue(vm)!).Cast<object>().Where(d => Matches(d, target)).ToArray();
        if (matches.Length != 1) return "device-not-unique-or-absent";
        var d = matches[0];
        if (state.GetValue(d)?.ToString() != "Available") return "device-not-available";
        if (DateTime.UtcNow - (DateTime)lastSeen.GetValue(d)! > TimeSpan.FromSeconds(10)) return "device-stale";
        candidate = d;
        return "ready";
    }
    internal object? GetConnectedUsbSession(object vm) => Capture(vm) == null ? null : session.GetValue(vm);
    internal Task ConnectAsync(object vm, object device) => (Task)(connect.Invoke(vm, new[] { device }) ?? throw new InvalidOperationException("No connection task"));
}
