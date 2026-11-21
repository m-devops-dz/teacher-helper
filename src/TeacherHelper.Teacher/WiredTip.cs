using System.Net.NetworkInformation;
using System.Net.Sockets;
using TeacherHelper.Shared;

namespace TeacherHelper.Teacher;

/// <summary>
/// "Use a network cable" tip for a teacher PC on Wi-Fi: everything the class receives (shared screen, files,
/// thumbnails) goes through the teacher's link, so a cable there helps every PC. Shown on the first start of each
/// day during the first week, then once a month; never while the PC is on a cable.
/// </summary>
static class WiredTip
{
    public const string Text =
        "تنبيه: من الأحسن استخدام خيط شبكة (كابل) وليس الواي فاي مع حاسوب الأستاذ لأداء أفضل.\n\n" +
        "كل ما يصل إلى التلاميذ (عرض الشاشة، الملفات، الصور المصغرة، الاختبارات) يمرّ عبر اتصال حاسوب الأستاذ، " +
        "فوصله بالموزّع (Router / Switch) بخيط شبكة يجعل القسم كله أسرع وأكثر ثباتاً.";

    /// <summary>True when the tip should show now; it is then recorded as shown today.</summary>
    public static bool Due(TeacherSettings s)
    {
        var today = DateTime.Today;
        if (s.WiredTipLast?.Date == today || !OnWifiOnly()) return false;
        s.WiredTipFirst ??= today;
        bool firstWeek = today < s.WiredTipFirst.Value.Date.AddDays(7);
        if (!firstWeek && s.WiredTipLast is { } last && today < last.Date.AddMonths(1)) return false;
        s.WiredTipLast = today;
        s.Save();
        return true;
    }

    /// <summary>Connected through Wi-Fi, with no real network cable in use.</summary>
    static bool OnWifiOnly()
    {
        try
        {
            bool wifi = false, wired = false;
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || !HasAddress(nic)) continue;
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) wifi = true;
                else if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet
                             or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.FastEthernetFx
                         && !IsVirtual(nic.Description + " " + nic.Name))
                    wired = true;
            }
            return wifi && !wired;
        }
        catch (Exception ex)
        {
            Log.Info("Network type check failed: " + ex.Message);
            return false;
        }
    }

    static bool HasAddress(NetworkInterface nic) =>
        nic.GetIPProperties().UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork
                                                        && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal));

    /// <summary>VirtualBox / VMware / Hyper-V / VPN adapters look like Ethernet but are no cable.</summary>
    static bool IsVirtual(string text) =>
        new[] { "virtual", "vmware", "hyper-v", "vbox", "tap-", "tunnel", "bluetooth", "loopback", "wan miniport", "npcap" }
            .Any(w => text.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0);
}
