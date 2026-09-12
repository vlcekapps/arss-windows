param()

$ErrorActionPreference = 'Stop'
$monitoringSource = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\Services\BackgroundFeedMonitoring.cs') -Raw
# The C# COM binder can translate HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND) into
# FileNotFoundException instead of COMException. Keep the catch class-independent,
# but narrow its filter to precisely the missing-task HRESULT.
$missingTaskCatch = 'try\s*\{\s*taskObject\s*=\s*folder\.GetTask\(name\);\s*\}\s*(?://[^\r\n]*\r?\n\s*)*catch\s*\(Exception\s+(?<error>\w+)\)\s*when\s*\(\k<error>\.HResult\s*==\s*unchecked\(\(int\)0x80070002\)\)\s*\{\s*\}'
if (-not [regex]::IsMatch($monitoringSource, $missingTaskCatch)) {
    throw 'Missing-task handling must catch Exception and filter exactly HRESULT 0x80070002, not require COMException or suppress other errors.'
}

if (-not ('ArssBackgroundMissingTaskProbe' -as [type])) {
    Add-Type -TypeDefinition @'
using System;

public static class ArssBackgroundMissingTaskProbe
{
    public static string Verify(object folder, string name)
    {
        dynamic tasks = folder;
        try { tasks.GetTask(name); }
        catch (Exception error) when (error.HResult == unchecked((int)0x80070002))
        {
            return error.GetType().FullName;
        }
        throw new InvalidOperationException("The unique validation task unexpectedly exists.");
    }
}
'@
}

$taskService = New-Object -ComObject 'Schedule.Service'
$taskFolder = $null
try {
    $taskService.Connect()
    $taskFolder = $taskService.GetFolder('\')
    $validationName = 'ARSS-MissingTaskProbe-' + [Guid]::NewGuid().ToString('N')
    # GetTask is read-only. No call in this probe registers, deletes, enables,
    # disables or runs a task; it only looks up a unique nonexistent name.
    $exceptionClass = [ArssBackgroundMissingTaskProbe]::Verify($taskFolder, $validationName)
    Write-Output "C# dynamic COM lookup handled missing task as $exceptionClass by HRESULT 0x80070002. Source guard passed; no task was changed."
} finally {
    if ($null -ne $taskFolder) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($taskFolder) }
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($taskService)
}
