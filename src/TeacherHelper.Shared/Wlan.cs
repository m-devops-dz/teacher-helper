using System.Runtime.InteropServices;
using System.Text;

namespace TeacherHelper.Shared;

/// <summary>State of the PC's Wi-Fi adapter.</summary>
public sealed class WlanStatus
{
    public Guid Interface { get; set; }
    public WlanState State { get; set; }

    /// <summary>Network the adapter is on (only when <see cref="State"/> is <see cref="WlanState.Connected"/>).</summary>
    public string? Ssid { get; set; }

    /// <summary>Connecting, authenticating, disconnecting...: Windows is working on it, leave the adapter alone.</summary>
    public bool Busy => State is WlanState.Associating or WlanState.Discovering or WlanState.Authenticating or WlanState.Disconnecting;
}

public enum WlanState
{
    NotReady = 0,
    Connected = 1,
    AdHoc = 2,
    Disconnecting = 3,
    Disconnected = 4,
    Associating = 5,
    Discovering = 6,
    Authenticating = 7,
}

/// <summary>A network in the adapter's list (the one Windows keeps from its own periodic scans).</summary>
public sealed class WlanNetwork
{
    public string Ssid { get; set; } = "";
    public string? ProfileName { get; set; }
    public int Signal { get; set; }
    public bool Connected { get; set; }
}

/// <summary>
/// Native Wi-Fi API (wlanapi.dll, Windows Vista and later). A standard user can read the state, list networks and
/// connect to a network Windows already has a profile for. No adapter or the WLAN service stopped: empty results.
/// </summary>
public static class Wlan
{
    const int ClientVersion = 2;
    const int OpcodeCurrentConnection = 7;
    const int ModeProfile = 0, BssInfrastructure = 1;
    const int FlagConnected = 1, FlagHasProfile = 2;

    // Offsets in WLAN_INTERFACE_INFO_LIST / WLAN_AVAILABLE_NETWORK_LIST / WLAN_CONNECTION_ATTRIBUTES (all 4-byte aligned).
    const int ListHeader = 8, InterfaceInfoSize = 16 + 512 + 4, AvailableNetworkSize = 628;
    const int ConnectionSsid = 4 + 4 + 512;
    const int NetworkSsid = 512, NetworkSignal = 604, NetworkFlags = 620;

    static readonly object Gate = new();

    /// <summary>The Wi-Fi adapter in use (the connected one if there are several); null = no Wi-Fi on this PC.</summary>
    public static WlanStatus? Status()
    {
        lock (Gate)
        {
            return WithHandle(h =>
            {
                WlanStatus? first = null;
                foreach (var kv in Interfaces(h))
                {
                    var status = new WlanStatus { Interface = kv.Key, State = kv.Value };
                    if (kv.Value == WlanState.Connected) status.Ssid = CurrentSsid(h, kv.Key);
                    if (status.Ssid is not null) return status;
                    first ??= status;
                }
                return first;
            });
        }
    }

    /// <summary>Networks in range, strongest first, one entry per SSID (the one with a profile if any).</summary>
    public static List<WlanNetwork> Networks(Guid iface)
    {
        lock (Gate)
        {
            return WithHandle(h =>
            {
                var result = new List<WlanNetwork>();
                if (WlanGetAvailableNetworkList(h, ref iface, 0, IntPtr.Zero, out var list) != 0) return result;
                try
                {
                    int n = Marshal.ReadInt32(list);
                    for (int i = 0; i < n; i++)
                    {
                        var item = list + ListHeader + i * AvailableNetworkSize;
                        var ssid = ReadSsid(item + NetworkSsid);
                        if (ssid.Length == 0) continue; // hidden network without a profile
                        int flags = Marshal.ReadInt32(item + NetworkFlags);
                        var profile = (flags & FlagHasProfile) != 0 ? Marshal.PtrToStringUni(item) : null;
                        result.Add(new WlanNetwork
                        {
                            Ssid = ssid,
                            ProfileName = string.IsNullOrEmpty(profile) ? null : profile,
                            Signal = Marshal.ReadInt32(item + NetworkSignal),
                            Connected = (flags & FlagConnected) != 0,
                        });
                    }
                }
                finally
                {
                    WlanFreeMemory(list);
                }
                return result
                    .GroupBy(x => x.Ssid)
                    .Select(g => g.OrderByDescending(x => x.ProfileName is not null).ThenByDescending(x => x.Signal).First())
                    .OrderByDescending(x => x.Signal)
                    .ToList();
            }) ?? new List<WlanNetwork>();
        }
    }

    /// <summary>Asks the adapter for a fresh scan (results a few seconds later). Use sparingly.</summary>
    public static void Scan(Guid iface)
    {
        lock (Gate) WithHandle(h => WlanScan(h, ref iface, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero));
    }

    /// <summary>Connects with an existing profile; returns the Win32 error code (0 = request accepted).</summary>
    public static int Connect(Guid iface, string profileName)
    {
        lock (Gate)
        {
            return WithHandle(h =>
            {
                var p = new ConnectionParameters { Mode = ModeProfile, Profile = profileName, BssType = BssInfrastructure };
                return WlanConnect(h, ref iface, ref p, IntPtr.Zero);
            }, fallback: -1);
        }
    }

    const int OpcodeRadioState = 4;
    const int RadioOn = 1, RadioOff = 2;

    /// <summary>
    /// Turns the software radio of every Wi-Fi adapter on where it is off (airplane mode left on while the radio
    /// management service was stopped). The hardware switch cannot be changed. Returns how many radios were turned on.
    /// Needs administrator rights.
    /// </summary>
    public static int TurnRadiosOn()
    {
        lock (Gate)
        {
            return WithHandle(h =>
            {
                int turnedOn = 0;
                foreach (var kv in Interfaces(h))
                {
                    var iface = kv.Key;
                    if (WlanQueryInterface(h, ref iface, OpcodeRadioState, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0) continue;
                    var off = new List<int>();
                    try
                    {
                        // WLAN_RADIO_STATE: number of PHYs, then WLAN_PHY_RADIO_STATE { index, software, hardware }.
                        int phys = Math.Min(64, Marshal.ReadInt32(data));
                        for (int i = 0; i < phys; i++)
                        {
                            var phy = data + 4 + i * 12;
                            if (Marshal.ReadInt32(phy + 4) == RadioOff) off.Add(Marshal.ReadInt32(phy));
                        }
                    }
                    finally
                    {
                        WlanFreeMemory(data);
                    }
                    foreach (int index in off)
                    {
                        var state = Marshal.AllocHGlobal(12);
                        try
                        {
                            Marshal.WriteInt32(state, index);
                            Marshal.WriteInt32(state + 4, RadioOn);
                            Marshal.WriteInt32(state + 8, 0);
                            if (WlanSetInterface(h, ref iface, OpcodeRadioState, 12, state, IntPtr.Zero) == 0) turnedOn++;
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(state);
                        }
                    }
                }
                return turnedOn;
            });
        }
    }

    static T WithHandle<T>(Func<IntPtr, T> body, T fallback = default!)
    {
        IntPtr h;
        try
        {
            if (WlanOpenHandle(ClientVersion, IntPtr.Zero, out _, out h) != 0) return fallback;
        }
        catch (DllNotFoundException)
        {
            return fallback; // Windows Server / stripped builds without wlanapi.dll
        }
        try { return body(h); }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
    }

    static List<KeyValuePair<Guid, WlanState>> Interfaces(IntPtr h)
    {
        var result = new List<KeyValuePair<Guid, WlanState>>();
        if (WlanEnumInterfaces(h, IntPtr.Zero, out var list) != 0) return result;
        try
        {
            int n = Marshal.ReadInt32(list);
            for (int i = 0; i < n; i++)
            {
                var item = list + ListHeader + i * InterfaceInfoSize;
                var id = (Guid)Marshal.PtrToStructure(item, typeof(Guid))!;
                var state = (WlanState)Marshal.ReadInt32(item + 16 + 512);
                result.Add(new KeyValuePair<Guid, WlanState>(id, state));
            }
        }
        finally
        {
            WlanFreeMemory(list);
        }
        return result;
    }

    static string? CurrentSsid(IntPtr h, Guid iface)
    {
        if (WlanQueryInterface(h, ref iface, OpcodeCurrentConnection, IntPtr.Zero, out _, out var data, IntPtr.Zero) != 0)
            return null;
        try
        {
            var ssid = ReadSsid(data + ConnectionSsid);
            return ssid.Length == 0 ? null : ssid;
        }
        finally
        {
            WlanFreeMemory(data);
        }
    }

    /// <summary>DOT11_SSID: a length then up to 32 bytes, normally UTF-8.</summary>
    static string ReadSsid(IntPtr p)
    {
        int len = Math.Min(32, Marshal.ReadInt32(p));
        if (len <= 0) return "";
        var bytes = new byte[len];
        Marshal.Copy(p + 4, bytes, 0, len);
        return Encoding.UTF8.GetString(bytes);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ConnectionParameters
    {
        public int Mode;
        [MarshalAs(UnmanagedType.LPWStr)] public string Profile;
        public IntPtr Ssid;
        public IntPtr BssidList;
        public int BssType;
        public int Flags;
    }

    [DllImport("wlanapi.dll")]
    static extern int WlanOpenHandle(int clientVersion, IntPtr reserved, out int negotiatedVersion, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern void WlanFreeMemory(IntPtr memory);

    [DllImport("wlanapi.dll")]
    static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr valueType);

    [DllImport("wlanapi.dll")]
    static extern int WlanGetAvailableNetworkList(IntPtr handle, ref Guid iface, int flags, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    static extern int WlanSetInterface(IntPtr handle, ref Guid iface, int opcode, int size, IntPtr data, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern int WlanScan(IntPtr handle, ref Guid iface, IntPtr ssid, IntPtr ie, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern int WlanConnect(IntPtr handle, ref Guid iface, ref ConnectionParameters parameters, IntPtr reserved);
}
