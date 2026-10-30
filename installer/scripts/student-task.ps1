# Registers the scheduled task that starts the student agent for every user at logon,
# and re-launches it every minute if it was closed (the agent itself is single-instance).
param([Parameter(Mandatory = $true)][string]$Exe)
$ErrorActionPreference = 'Stop'

# "Users" group, resolved from its SID so it also works on Arabic/French Windows.
$users = (New-Object System.Security.Principal.SecurityIdentifier 'S-1-5-32-545').Translate(
    [System.Security.Principal.NTAccount]).Value

$action = New-ScheduledTaskAction -Execute $Exe
$atLogon = New-ScheduledTaskTrigger -AtLogOn
$watchdog = New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Minutes 1)
$principal = New-ScheduledTaskPrincipal -GroupId $users -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
    -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -StartWhenAvailable

Register-ScheduledTask -TaskName 'TeacherHelper Student' -Action $action -Trigger $atLogon, $watchdog `
    -Principal $principal -Settings $settings -Force | Out-Null
