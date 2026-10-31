using System.Globalization;
using System.Security.Principal;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Scheduled task that starts the agent for every user at logon and restarts it every minute if it was closed
/// (the agent is single-instance, so extra starts exit at once). Registered by the installer through
/// "TeacherHelper.Student.exe --register-task", using the Task Scheduler COM API directly: stripped-down
/// Windows 7 builds often have no PowerShell.
/// </summary>
static class StudentTask
{
    public const string Name = "TeacherHelper Student";

    const int TriggerTime = 1, TriggerLogon = 9, ActionExec = 0;
    const int InstancesIgnoreNew = 2, RunLevelLeastPrivilege = 0;
    const int CreateOrUpdate = 6, LogonGroup = 4;

    public static int Register(string exePath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler not available");
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();

            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = "Teacher Helper student agent: starts at logon, restarted every minute if closed.";

            // "Users" group by SID, so it also works on Arabic / French Windows.
            task.Principal.GroupId = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)
                .Translate(typeof(NTAccount)).Value;
            task.Principal.RunLevel = RunLevelLeastPrivilege;

            task.Settings.MultipleInstances = InstancesIgnoreNew;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.ExecutionTimeLimit = "PT0S";
            task.Settings.StartWhenAvailable = true;

            task.Triggers.Create(TriggerLogon);
            dynamic watchdog = task.Triggers.Create(TriggerTime);
            watchdog.StartBoundary = DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
            watchdog.Repetition.Interval = "PT1M"; // no Duration = forever

            dynamic action = task.Actions.Create(ActionExec);
            action.Path = exePath;

            service.GetFolder("\\").RegisterTaskDefinition(Name, task, CreateOrUpdate, null, null, LogonGroup);
            Log.Info($"Scheduled task '{Name}' registered for {exePath}");
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Registering the scheduled task failed", ex);
            return 1;
        }
    }
}
