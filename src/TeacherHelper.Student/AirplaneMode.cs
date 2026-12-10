using System.ServiceProcess;
using Microsoft.Win32;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Airplane mode blocked while the teacher restricts the Wi-Fi networks (<see cref="RestrictionsPayload.BlockAirplaneMode"/>):
/// on Windows 10 a student turned it on and left the class network, and the Wi-Fi guard cannot bring the PC back
/// (it never switches a radio on, and with the radio off Windows lists no network).
/// <para>
/// Instead of fighting the switch, the switch is taken away: the Radio Management Service (RmSvc), which runs airplane
/// mode, is stopped and disabled, so the airplane button no longer works. If airplane mode is on at that moment it is
/// turned off once (the saved state and the Wi-Fi radio). Done as SYSTEM by "--apply-policies"; the service's start type
/// found is kept in HKLM and put back when the option is turned off or the student program is uninstalled. A service an
/// administrator had disabled already stays disabled. Windows 7 has no such service: nothing to do.
/// </para>
/// </summary>
static class AirplaneMode
{
    const string Service = "RmSvc";
    const string ServiceKey = @"SYSTEM\CurrentControlSet\Services\" + Service;
    const string RadioKey = @"SYSTEM\CurrentControlSet\Control\RadioManagement";
    const string SavedKey = @"SOFTWARE\TeacherHelper\Airplane";
    const int Disabled = 4;

    public static void Apply(bool block)
    {
        try
        {
            using var svc = Registry.LocalMachine.OpenSubKey(ServiceKey, writable: true);
            if (svc is null) return; // Windows 7, or a stripped Windows
            if (block) Block(svc);
            else Unblock(svc);
        }
        catch (Exception ex)
        {
            Log.Error("Airplane mode setting failed", ex);
        }
    }

    static void Block(RegistryKey svc)
    {
        int start = svc.GetValue("Start") is int s ? s : 3;
        if (start != Disabled)
        {
            using var saved = Registry.LocalMachine.CreateSubKey(SavedKey)!;
            if (saved.GetValue("Start") is null) saved.SetValue("Start", start, RegistryValueKind.DWord);
            svc.SetValue("Start", Disabled, RegistryValueKind.DWord);
            Log.Info("Airplane mode: radio management service disabled");
        }
        Stop();

        // Airplane mode was on: off in the state the service reads when it starts again, and the Wi-Fi radio on now.
        using var radio = Registry.LocalMachine.OpenSubKey(RadioKey, writable: true);
        if (radio?.GetValue("SystemRadioState") is int state && state != 0)
        {
            radio.SetValue("SystemRadioState", 0, RegistryValueKind.DWord);
            int on = Wlan.TurnRadiosOn();
            Log.Info($"Airplane mode was on: turned off ({on} Wi-Fi radio(s) turned on)");
        }
    }

    static void Unblock(RegistryKey svc)
    {
        using var saved = Registry.LocalMachine.OpenSubKey(SavedKey, writable: true);
        if (saved?.GetValue("Start") is not int start) return; // not ours
        svc.SetValue("Start", start, RegistryValueKind.DWord);
        saved.DeleteValue("Start", throwOnMissingValue: false);
        Log.Info("Airplane mode: radio management service put back");
        try
        {
            using var sc = new ServiceController(Service);
            if (sc.Status == ServiceControllerStatus.Stopped) sc.Start(); // the airplane button works again without a restart
        }
        catch (Exception ex)
        {
            Log.Error("Starting the radio management service failed", ex);
        }
    }

    static void Stop()
    {
        try
        {
            using var sc = new ServiceController(Service);
            if (sc.Status == ServiceControllerStatus.Stopped) return;
            sc.Stop();
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
            Log.Info("Airplane mode: radio management service stopped");
        }
        catch (Exception ex)
        {
            Log.Error("Stopping the radio management service failed", ex);
        }
    }
}
