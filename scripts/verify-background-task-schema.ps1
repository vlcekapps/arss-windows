param(
    [string]$CoreAssembly = (Join-Path $PSScriptRoot '..\ARSS.Core\bin\Debug\net10.0\ARSS.Core.dll')
)

$ErrorActionPreference = 'Stop'
# This is a read-only Task Scheduler schema probe. Flag 1 is TASK_VALIDATE_ONLY,
# never TASK_CREATE (2), TASK_UPDATE (4) or TASK_CREATE_OR_UPDATE (6).
[void][System.Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $CoreAssembly).Path)
$taskIdentity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$taskSid = $taskIdentity.User.Value
$taskService = New-Object -ComObject 'Schedule.Service'
$taskFolder = $null
try {
    $taskService.Connect()
    $taskFolder = $taskService.GetFolder('\')
    $validationName = 'ARSS-SchemaValidation-' + [Guid]::NewGuid().ToString('N')
    $validationExe = Join-Path ([System.IO.Path]::GetTempPath()) 'ARSS schema & path\ARSS.exe'
    $checkedCount = 0
    foreach ($voice in @($false, $true)) {
        foreach ($kind in [Enum]::GetValues([ARSS.Core.Monitoring.MonitorKind])) {
            foreach ($minutes in [ARSS.Core.Storage.AppSettings]::SupportedCheckIntervalMinutes) {
                if ($minutes -eq 0) { continue }
                $taskXml = [ARSS.Core.Monitoring.BackgroundTaskPolicy]::CreateXml(
                    $kind, $minutes, $validationExe, $taskSid, [DateTimeOffset]::Now.AddMinutes($minutes), $voice)
                if (-not [ARSS.Core.Monitoring.BackgroundTaskPolicy]::IsOwned(
                    $taskXml, $kind, $validationExe, $taskSid, $voice)) {
                    throw 'Generated task definition does not match its expected ordinary or voice owner.'
                }
                if ([ARSS.Core.Monitoring.BackgroundTaskPolicy]::IsOwned(
                    $taskXml, $kind, $validationExe, $taskSid, (-not $voice))) {
                    throw 'Ordinary and voice task ownership unexpectedly overlaps.'
                }
                [void]$taskFolder.RegisterTask($validationName, $taskXml, 1, $taskSid, $null, 3, $null)
                $checkedCount++
            }
        }
    }
    try {
        [void]$taskFolder.GetTask($validationName)
        throw 'Validation unexpectedly registered a task.'
    } catch {
        $probeError = $_.Exception
        $missingTask = $false
        while ($null -ne $probeError) {
            if ($probeError.HResult -eq -2147024894) { $missingTask = $true; break }
            $probeError = $probeError.InnerException
        }
        if (-not $missingTask) { throw }
    }
    Write-Output "Validated $checkedCount ordinary and voice background task definitions using TASK_VALIDATE_ONLY; no task was registered."
} finally {
    if ($null -ne $taskFolder) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($taskFolder) }
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($taskService)
    $taskIdentity.Dispose()
}
