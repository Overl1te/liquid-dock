[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('Enable','Remove')][string]$Mode,
      [Parameter(Mandatory)][string]$TargetExe)
$ErrorActionPreference = 'Stop'
try {
    $target = [IO.Path]::GetFullPath($TargetExe)
    $expected = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs\Liquid Dock\LiquidDock.exe'))
    if ($target -ine $expected) { throw 'Refusing unexpected installation path.' }
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $sid = $identity.User.Value
    $account = $identity.Name
    $taskName = 'LiquidDock-' + $sid
    $runKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
    $runName = 'LiquidDock'
    $quoted = '"' + $target + '"'
    $legacy = $quoted + ' --startup'
    $existingRun = $null
    if (Test-Path -LiteralPath $runKey) { $existingRun = (Get-Item -LiteralPath $runKey).GetValue($runName, $null) }
    $ownsRun = $existingRun -is [string] -and ($existingRun -ieq $quoted -or $existingRun -ieq $legacy)
    $scheduler = New-Object -ComObject Schedule.Service
    $scheduler.Connect()
    $folder = $scheduler.GetFolder('\')
    $task = $null
    try { $task = $folder.GetTask($taskName) }
    catch {
        $hresult = $_.Exception.HResult
        if ($_.Exception.InnerException) { $hresult = $_.Exception.InnerException.HResult }
        if ($hresult -ne -2147024894 -and $hresult -ne -2147216625) { throw }
    }
    function PrincipalSid([string]$Name) {
        if ($Name -match '^S-1-') { return $Name }
        return (New-Object Security.Principal.NTAccount($Name)).Translate([Security.Principal.SecurityIdentifier]).Value
    }
    function OwnsTask($candidate) {
        if ($null -eq $candidate) { return $false }
        $definition = $candidate.Definition
        if ($definition.Actions.Count -ne 1 -or (PrincipalSid ([string]$definition.Principal.UserId)) -ne $sid) { return $false }
        $action = $definition.Actions.Item(1)
        return $action.Type -eq 0 -and $action.Path -ieq $target -and $action.Arguments -ceq '--startup'
    }
    $ownsTask = OwnsTask $task
    if ($Mode -eq 'Remove') {
        if ($ownsTask) { $folder.DeleteTask($taskName, 0) }
        if ($ownsRun) { Remove-ItemProperty -LiteralPath $runKey -Name $runName }
        exit 0
    }
    if (($null -ne $task -and !$ownsTask) -or ($null -ne $existingRun -and !$ownsRun)) {
        throw 'A different startup item owns the LiquidDock name; left unchanged.'
    }
    if ($ownsTask) {
        if (!$task.Enabled) { $task.Enabled = $true }
        if (!$task.Enabled) { throw 'Could not enable existing Liquid Dock task.' }
    } else {
        $definition = $scheduler.NewTask(0)
        $definition.RegistrationInfo.Description = "Start Liquid Dock at this user's Windows sign-in."
        $definition.Principal.UserId = $account
        $definition.Principal.LogonType = 3
        $definition.Principal.RunLevel = 0
        $definition.Settings.Enabled = $true
        $definition.Settings.MultipleInstances = 2
        $definition.Settings.RunOnlyIfIdle = $false
        $definition.Settings.RunOnlyIfNetworkAvailable = $false
        $definition.Settings.DisallowStartIfOnBatteries = $false
        $definition.Settings.StopIfGoingOnBatteries = $false
        $definition.Settings.ExecutionTimeLimit = 'PT0S'
        $trigger = $definition.Triggers.Create(9)
        $trigger.UserId = $account
        $trigger.Enabled = $true
        $trigger.Delay = 'PT0S'
        $action = $definition.Actions.Create(0)
        $action.Path = $target
        $action.Arguments = '--startup'
        $action.WorkingDirectory = [IO.Path]::GetDirectoryName($target)
        $registered = $folder.RegisterTaskDefinition($taskName, $definition, 2, $account, $null, 3, $null)
        if (!$registered.Enabled -or !(OwnsTask $registered)) { throw 'Logon task verification failed.' }
    }
    if ($ownsRun) { Remove-ItemProperty -LiteralPath $runKey -Name $runName }
    exit 0
}
catch { Write-Error $_ -ErrorAction Continue; exit 1 }
