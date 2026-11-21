using System.Globalization;
using System.Security.Principal;
using TeacherHelper.Shared;

namespace TeacherHelper.Student;

/// <summary>
/// Scheduled task that starts the agent at logon and restarts it every minute if it was closed (in one session; the
/// other seats of a multiseat PC get theirs at sign-in from the installer's machine-wide "Run" entry)
/// (the agent is single-instance, so extra starts exit at once; after "Exit" with the class password they also exit
/// until the next sign-in). It runs "with highest privileges": as administrator,
/// without any prompt, for students whose account is an administrator (so the teacher can control administrator
/// programs and install updates); as the normal user otherwise. Registered by the installer through
/// "TeacherHelper.Student.exe --register-task", using the Task Scheduler COM API directly: stripped-down
/// Windows 7 builds often have no PowerShell.
/// </summary>
static class StudentTask
{
    public const string Name = "TeacherHelper Student";

    /// <summary>Runs "--apply-policies" as SYSTEM when the agent asks (see <see cref="Restrictions"/>).</summary>
    public const string PolicyName = "TeacherHelper Policies";

    /// <summary>Runs "--deep-freeze" as SYSTEM when the agent asks (see <see cref="DeepFreeze"/>).</summary>
    public const string DeepFreezeName = "TeacherHelper DeepFreeze";

    /// <summary>Runs "--admin-task" as SYSTEM when the agent asks (see <see cref="AdminTask"/>).</summary>
    public const string AdminName = "TeacherHelper Admin";

    /// <summary>
    /// SYSTEM tasks of older versions, removed on install: 1.2.3-1.2.4 (signed updates and control), 1.3.5-1.3.7
    /// (started the agent in the other seats; replaced by the "Run" entry, which antivirus programs mind less).
    /// </summary>
    static readonly string[] OldTasks = { "TeacherHelper Upgrade", "TeacherHelper Input", "TeacherHelper Sessions" };

    const int TriggerTime = 1, TriggerLogon = 9, ActionExec = 0;
    const int InstancesQueue = 1, InstancesIgnoreNew = 2, RunLevelHighest = 1;
    const int CreateOrUpdate = 6, LogonGroup = 4, LogonServiceAccount = 5;

    /// <summary>SYSTEM and administrators manage the SYSTEM tasks; signed-in users may only read and start them.</summary>
    const string PolicyTaskSddl = "D:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;AU)";

    public static int Register(string exePath)
    {
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler not available");
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();

            dynamic task = service.NewTask(0);
            task.RegistrationInfo.Description = "MyClassRoom student agent: starts at logon, restarted every minute if closed.";

            // "Users" group by SID, so it also works on Arabic / French Windows.
            task.Principal.GroupId = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)
                .Translate(typeof(NTAccount)).Value;
            task.Principal.RunLevel = RunLevelHighest;

            // Instances are counted per task, not per user, and the every-minute restart only reaches one session:
            // the other seats of a multiseat PC get their agent from the "Run" entry instead.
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
            RunAsAdminFlag.Clear(exePath);

            RegisterSystemTask(service, exePath, PolicyName, "--apply-policies",
                "MyClassRoom: applies the teacher's restrictions (Task Manager, Ctrl+Alt+Del) to the signed-in students.");
            RegisterSystemTask(service, exePath, DeepFreezeName, "--deep-freeze",
                "MyClassRoom: thaws or freezes Deep Freeze on the teacher's request and restarts the PC.");
            RegisterSystemTask(service, exePath, AdminName, "--admin-task",
                "MyClassRoom: runs what the teacher signed with the class's teacher key (program updates, administrator commands).");
            foreach (var old in OldTasks)
            {
                try { service.GetFolder("\\").DeleteTask(old, 0); }
                catch { } // not there
            }
            return 0;
        }
        catch (Exception ex)
        {
            Log.Error("Registering the scheduled task failed", ex);
            return 1;
        }
    }

    static void RegisterSystemTask(dynamic service, string exePath, string name, string arguments, string description)
    {
        // By SID: the account is called "Système" on French Windows.
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Translate(typeof(NTAccount)).Value;
        dynamic task = service.NewTask(0);
        task.RegistrationInfo.Description = description;
        task.Principal.UserId = system;
        task.Principal.LogonType = LogonServiceAccount;
        task.Principal.RunLevel = RunLevelHighest;
        task.Settings.MultipleInstances = InstancesQueue; // the latest request is always applied
        task.Settings.DisallowStartIfOnBatteries = false;
        task.Settings.StopIfGoingOnBatteries = false;
        task.Settings.ExecutionTimeLimit = "PT5M";
        task.Settings.AllowDemandStart = true;

        dynamic action = task.Actions.Create(ActionExec);
        action.Path = exePath;
        action.Arguments = arguments;

        service.GetFolder("\\").RegisterTaskDefinition(name, task, CreateOrUpdate, system, null, LogonServiceAccount, PolicyTaskSddl);
        Log.Info($"Scheduled task '{name}' registered");
    }

    /// <summary>From the agent (not elevated): the task's security lets any signed-in user start it.</summary>
    public static void RunPolicyTask() => RunSystemTask(PolicyName);

    /// <summary>From the agent (not elevated): starts the SYSTEM task that drives Deep Freeze.</summary>
    public static void RunDeepFreezeTask() => RunSystemTask(DeepFreezeName);

    public static void RunSystemTask(string name)
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler not available");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        service.GetFolder("\\").GetTask(name).Run(null);
    }
}
