[CmdletBinding()]
param(
    [ValidateSet("x86", "x64", "ARM64")]
    [string] $Platform,

    [ValidateSet("win-x86", "win-x64", "win-arm64")]
    [string] $ExpectedRuntimeIdentifier
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$expectedMatrix = [ordered]@{
    x86 = "win-x86"
    x64 = "win-x64"
    ARM64 = "win-arm64"
}

if ($Platform) {
    $cases = [ordered]@{ $Platform = $expectedMatrix[$Platform] }
} else {
    $cases = $expectedMatrix
}

if ($ExpectedRuntimeIdentifier -and -not $Platform) {
    throw "ExpectedRuntimeIdentifier requires Platform."
}

if ($ExpectedRuntimeIdentifier -and $expectedMatrix[$Platform] -ne $ExpectedRuntimeIdentifier) {
    throw "CI matrix maps $Platform to $ExpectedRuntimeIdentifier; expected $($expectedMatrix[$Platform])."
}

$projectPath = Join-Path (Split-Path -Parent $PSScriptRoot) "ARSS.csproj"

foreach ($entry in $cases.GetEnumerator()) {
    $baseArguments = @(
        "msbuild"
        $projectPath
        "-nologo"
        "-p:Configuration=Release"
        "-p:Platform=$($entry.Key)"
        "-p:PublishProfile=__clean_checkout_has_no_profile__"
        "-getProperty:Platform,RuntimeIdentifier,SelfContained,PublishTrimmed"
    )

    $evaluations = [ordered]@{
        "project defaults" = $baseArguments
        "explicit CI properties" = $baseArguments + @(
            "-p:AppRuntimeIdentifier=$($entry.Value)"
            "-p:AppSelfContained=true"
        )
    }

    foreach ($evaluation in $evaluations.GetEnumerator()) {
        $output = & dotnet @($evaluation.Value)
        if ($LASTEXITCODE -ne 0) {
            throw "MSBuild $($evaluation.Key) evaluation failed for $($entry.Key)."
        }

        $properties = (($output -join [Environment]::NewLine) | ConvertFrom-Json).Properties
        if ($properties.Platform -cne $entry.Key) {
            throw "Expected Platform=$($entry.Key), got $($properties.Platform)."
        }
        if ($properties.RuntimeIdentifier -cne $entry.Value) {
            throw "Expected RuntimeIdentifier=$($entry.Value), got $($properties.RuntimeIdentifier)."
        }
        if ($properties.SelfContained -ine "true") {
            throw "Expected SelfContained=true, got $($properties.SelfContained)."
        }
        if ($properties.PublishTrimmed -ine "false") {
            throw "Expected PublishTrimmed=false, got $($properties.PublishTrimmed)."
        }

        Write-Host "Verified $($entry.Key) $($evaluation.Key): RID=$($entry.Value), SelfContained=true, PublishTrimmed=false"
    }
}
