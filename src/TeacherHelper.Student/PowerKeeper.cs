using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// "No power saving" (<see cref="RestrictionsPayload.KeepAwake"/>). The teacher could not reach PCs whose screen saver
/// had started or whose monitor had gone off: by then the Wi-Fi card was in power save, which misses the teacher's
/// broadcast beacons, or the PC had gone to sleep.
/// <para>
/// This session, while the agent runs: no sleep, no monitor off, no screen saver (nothing written to the profile; it
/// ends with the process). The PC, when the agent is elevated: the Wi-Fi card at maximum performance, no USB selective
/// suspend (USB Wi-Fi sticks), no sleep or hibernation on mains power in the active power plan, and the network adapters
/// may not be turned off "to save power". The values found are kept in HKLM and put back when the option is turned off
/// or the student program is uninstalled.
/// </para>
/// </summary>
static class PowerKeeper
{
    const string SavedKey = @"SOFTWARE\TeacherHelper\Power";
    const string DevicesKey = SavedKey + @"\Devices";

    const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;
    const uint SPI_GETSCREENSAVEACTIVE = 0x10, SPI_SETSCREENSAVEACTIVE = 0x11;

    static readonly Guid SleepGroup = new("238C9FA8-0AAD-41ED-83F4-97BE242C8F20");
    static readonly Guid WifiGroup = new("19CBB8FA-5279-450E-9FAC-8A3D5FEDD0C1");
    static readonly Guid UsbGroup = new("2A737441-1930-4402-8D77-B2BEBBA308A3");

    sealed class Setting
    {
        public Setting(Guid group, Guid id, uint value, bool ac, bool dc)
        {
            Group = group;
            Id = id;
            Value = value;
            Ac = ac;
            Dc = dc;
        }

        public Guid Group { get; }
        public Guid Id { get; }
        public uint Value { get; }
        public bool Ac { get; }
        public bool Dc { get; }
    }

    static readonly Setting[] Settings =
    {
        new(WifiGroup, new Guid("12BBEBE6-58D6-4636-95BB-3217EF867C1A"), 0, ac: true, dc: true), // power saving mode: maximum performance
        new(UsbGroup, new Guid("48E6B7A6-50F5-4782-A5D4-53BB8F07E226"), 0, ac: true, dc: true),  // USB selective suspend: off
        new(SleepGroup, new Guid("29F6C1DB-86DA-48C5-9FDB-F2B67B1F44DA"), 0, ac: true, dc: false), // sleep after: never
        new(SleepGroup, new Guid("9D7815A6-7EE4-497E-8888-515A05F02364"), 0, ac: true, dc: false), // hibernate after: never
    };

    static bool? _session;
    static bool? _screenSaverWas;
    static bool? _machine;
    static readonly object MachineGate = new();

    /// <summary>On the UI thread (the execution state belongs to the calling thread).</summary>
    public static void Apply(bool on)
    {
        if (_session != on)
        {
            _session = on;
            try { ApplySession(on); }
            catch (Exception ex) { Log.Error("Power settings (session) failed", ex); }
        }
        if (_machine != on && ShellLauncher.IsElevated)
        {
            _machine = on;
            Task.Run(() => ApplyMachine(on));
        }
    }

    /// <summary>The agent is closing: the screen saver comes back (the execution state ends with the process).</summary>
    public static void Release()
    {
        if (_session != true) return;
        _session = null;
        try { ApplySession(false); }
        catch { }
    }

    static void ApplySession(bool on)
    {
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
        if (on)
        {
            int active = 0;
            if (SystemParametersInfo(SPI_GETSCREENSAVEACTIVE, 0, ref active, 0)) _screenSaverWas ??= active != 0;
            int none = 0;
            SystemParametersInfo(SPI_SETSCREENSAVEACTIVE, 0, ref none, 0); // not written to the profile
        }
        else if (_screenSaverWas == true)
        {
            int none = 0;
            SystemParametersInfo(SPI_SETSCREENSAVEACTIVE, 1, ref none, 0);
            _screenSaverWas = null;
        }
        Log.Info(on ? "Power: no sleep, monitor off or screen saver while the agent runs" : "Power: Windows power settings for this session");
    }

    // ---------------------------------------------------------------- PC (elevated)

    static void ApplyMachine(bool on)
    {
        // Several seats of a multiseat PC may do this at once.
        using var mutex = new Mutex(false, @"Global\TeacherHelper.Power");
        try
        {
            try { mutex.WaitOne(TimeSpan.FromSeconds(30)); }
            catch (AbandonedMutexException) { }
            lock (MachineGate)
            {
                if (on) KeepMachineAwake();
                else Restore();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Power settings (PC) failed", ex);
        }
        finally
        {
            try { mutex.ReleaseMutex(); }
            catch { }
        }
    }

    static void KeepMachineAwake()
    {
        using var saved = Registry.LocalMachine.CreateSubKey(SavedKey);
        var scheme = ActiveScheme();
        if (scheme is { } s)
        {
            bool changed = false;
            foreach (var setting in Settings)
            {
                if (setting.Ac) changed |= Write(saved!, s, setting, ac: true);
                if (setting.Dc) changed |= Write(saved!, s, setting, ac: false);
            }
            if (changed)
            {
                PowerSetActiveScheme(IntPtr.Zero, ref s);
                Log.Info("Power: Wi-Fi at maximum performance, no USB suspend, no sleep on mains power");
            }
        }

        int devices = 0;
        using var savedDevices = Registry.LocalMachine.CreateSubKey(DevicesKey);
        foreach (var pair in AdapterPowerSwitches())
        {
            var instance = pair.Key;
            var device = pair.Value;
            using (device)
            {
                if (!(bool)device["Enable"]) continue;
                if (savedDevices!.GetValue(instance) is null) savedDevices.SetValue(instance, 1, RegistryValueKind.DWord);
                device["Enable"] = false;
                device.Put();
                devices++;
            }
        }
        if (devices > 0) Log.Info($"Power: {devices} network adapter(s) may no longer be turned off to save power");
    }

    /// <summary>Returns true when the value had to change. The first value seen is the one kept for <see cref="Restore"/>.</summary>
    static bool Write(RegistryKey saved, Guid scheme, Setting setting, bool ac)
    {
        var group = setting.Group;
        var id = setting.Id;
        uint current;
        int err = ac ? PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref group, ref id, out current)
                     : PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref id, out current);
        if (err != 0 || current == setting.Value) return false; // not on this PC (no Wi-Fi, desktop without DC), or already so
        var name = $"{scheme}|{group}|{id}|{(ac ? "AC" : "DC")}";
        if (saved.GetValue(name) is null) saved.SetValue(name, unchecked((int)current), RegistryValueKind.DWord);
        err = ac ? PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref group, ref id, setting.Value)
                 : PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref id, setting.Value);
        return err == 0;
    }

    /// <summary>Puts back what <see cref="KeepMachineAwake"/> changed (also from the uninstaller).</summary>
    public static void Restore()
    {
        using (var saved = Registry.LocalMachine.OpenSubKey(SavedKey, writable: true))
        {
            if (saved is null) return;
            var active = ActiveScheme();
            bool activeChanged = false;
            foreach (var name in saved.GetValueNames())
            {
                var parts = name.Split('|');
                if (parts.Length != 4 || saved.GetValue(name) is not int value) continue;
                try
                {
                    var scheme = new Guid(parts[0]);
                    var group = new Guid(parts[1]);
                    var id = new Guid(parts[2]);
                    if (parts[3] == "AC") PowerWriteACValueIndex(IntPtr.Zero, ref scheme, ref group, ref id, unchecked((uint)value));
                    else PowerWriteDCValueIndex(IntPtr.Zero, ref scheme, ref group, ref id, unchecked((uint)value));
                    if (scheme == active) activeChanged = true;
                }
                catch (FormatException) { }
            }
            if (activeChanged && active is { } a) PowerSetActiveScheme(IntPtr.Zero, ref a);

            using (var savedDevices = saved.OpenSubKey("Devices"))
            {
                var instances = new HashSet<string>(savedDevices?.GetValueNames() ?? new string[0], StringComparer.OrdinalIgnoreCase);
                foreach (var pair in AdapterPowerSwitches())
                {
                    var instance = pair.Key;
                    var device = pair.Value;
                    using (device)
                    {
                        if (!instances.Contains(instance) || (bool)device["Enable"]) continue;
                        device["Enable"] = true;
                        device.Put();
                    }
                }
            }
        }
        Registry.LocalMachine.DeleteSubKeyTree(SavedKey, throwOnMissingSubKey: false);
        Log.Info("Power: settings put back as they were");
    }

    static Guid? ActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) != 0 || ptr == IntPtr.Zero) return null;
        try { return (Guid)Marshal.PtrToStructure(ptr, typeof(Guid))!; }
        finally { LocalFree(ptr); }
    }

    /// <summary>"Allow the computer to turn off this device to save power" of each physical network adapter.</summary>
    static List<KeyValuePair<string, ManagementObject>> AdapterPowerSwitches()
    {
        var result = new List<KeyValuePair<string, ManagementObject>>();
        var pnpIds = new List<string>();
        try
        {
            using var adapters = new ManagementObjectSearcher("SELECT PNPDeviceID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE");
            foreach (ManagementObject a in adapters.Get())
                using (a)
                    if (a["PNPDeviceID"] is string id && id.Length > 0) pnpIds.Add(id);

            using var switches = new ManagementObjectSearcher(@"root\WMI", "SELECT * FROM MSPower_DeviceEnable");
            foreach (ManagementObject s in switches.Get())
            {
                var instance = s["InstanceName"] as string ?? "";
                // "PCI\VEN_10EC&...\4&2B8260C3&0&00E4_0": the PnP id, then "_0".
                if (pnpIds.Any(id => instance.StartsWith(id + "_", StringComparison.OrdinalIgnoreCase))) result.Add(new KeyValuePair<string, ManagementObject>(instance, s));
                else s.Dispose();
            }
        }
        catch (Exception ex)
        {
            Log.Error("Power: network adapters could not be listed", ex);
        }
        return result;
    }

    [DllImport("kernel32.dll")]
    static extern uint SetThreadExecutionState(uint flags);

    [DllImport("kernel32.dll")]
    static extern IntPtr LocalFree(IntPtr mem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SystemParametersInfo(uint action, uint param, ref int value, uint winIni);

    [DllImport("powrprof.dll")]
    static extern int PowerGetActiveScheme(IntPtr root, out IntPtr scheme);

    [DllImport("powrprof.dll")]
    static extern int PowerSetActiveScheme(IntPtr root, ref Guid scheme);

    [DllImport("powrprof.dll")]
    static extern int PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    static extern int PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    static extern int PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);

    [DllImport("powrprof.dll")]
    static extern int PowerWriteDCValueIndex(IntPtr root, ref Guid scheme, ref Guid group, ref Guid setting, uint value);
}
