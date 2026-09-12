[CmdletBinding()]
param(
    [ValidateSet("x86", "x64", "ARM64")]
    [string] $Platform = "x64",

    [string] $InnoSetupCompiler,
    [string] $DotnetPath,
    [string] $OutputDirectory,

    # Reuse is explicit and is still subject to all release validation checks.
    [switch] $SkipPublish,
    [string] $PublishDirectory
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$Platform = switch ($Platform.ToLowerInvariant()) {
    "x86" { "x86" }
    "x64" { "x64" }
    "arm64" { "ARM64" }
}

$repoRoot = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$projectPath = Join-Path $repoRoot "ARSS.csproj"
[xml] $project = Get-Content -LiteralPath $projectPath -Raw

function Get-ProjectValue([string] $Name) {
    $nodes = @($project.SelectNodes("/Project/PropertyGroup/$Name"))
    if ($nodes.Count -ne 1 -or [string]::IsNullOrWhiteSpace($nodes[0].InnerText)) {
        throw "ARSS.csproj must contain exactly one explicit $Name value."
    }
    return $nodes[0].InnerText.Trim()
}

$version = Get-ProjectValue "Version"
$fileVersion = Get-ProjectValue "FileVersion"
$targetFramework = Get-ProjectValue "TargetFramework"
$minimumWindowsVersion = Get-ProjectValue "TargetPlatformMinVersion"
if ($version -notmatch '^\d+\.\d+\.\d+$' -or $fileVersion -notmatch '^\d+\.\d+\.\d+\.\d+$') {
    throw "Installer releases require numeric Version (a.b.c) and FileVersion (a.b.c.d)."
}
if (-not $fileVersion.StartsWith("$version.", [StringComparison]::Ordinal)) {
    throw "FileVersion must describe the same release as Version."
}
if ($minimumWindowsVersion -notmatch '^10\.0\.\d+\.0$') {
    throw "Unexpected TargetPlatformMinVersion: $minimumWindowsVersion."
}
# Inno's minimum Windows version does not use the trailing revision field.
$minimumWindowsVersion = $minimumWindowsVersion.Substring(0, $minimumWindowsVersion.Length - 2)
$runtimeIdentifiers = @{ x86 = "win-x86"; x64 = "win-x64"; ARM64 = "win-arm64" }
$runtimeIdentifier = $runtimeIdentifiers[$Platform]

function Get-SupportedCompilerVersion([string] $Candidate) {
    # ISCC's PE FileVersion is 0.0.0.0 even in the official 7.1.0 build.
    # Query the engine itself. Older compilers may not support --version.
    $PSNativeCommandUseErrorActionPreference = $false
    $versionText = (& $Candidate --version 2>&1 | Out-String).Trim()
    $parsedVersion = $null
    if ($LASTEXITCODE -eq 0 -and [version]::TryParse($versionText, [ref] $parsedVersion) -and
        $parsedVersion -ge [version] "7.1.0") {
        return $parsedVersion
    }
    return $null
}

function Resolve-Compiler {
    if ($InnoSetupCompiler) {
        return (Resolve-Path -LiteralPath $InnoSetupCompiler).Path
    }
    $candidates = [Collections.Generic.List[string]]::new()
    foreach ($baseDirectory in @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:LOCALAPPDATA)) {
        if (-not $baseDirectory) { continue }
        foreach ($relativeDirectory in @("Inno Setup 7", "Programs\Inno Setup 7")) {
            $candidate = Join-Path $baseDirectory "$relativeDirectory\ISCC.exe"
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $candidates.Add($candidate) }
        }
    }
    $onPath = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($onPath) { $candidates.Add($onPath.Source) }
    foreach ($candidate in $candidates) {
        if (Get-SupportedCompilerVersion $candidate) { return $candidate }
    }
    throw "Inno Setup 7.1.0+ was not found. Install it from https://jrsoftware.org/isdl.php or pass -InnoSetupCompiler."
}

$compilerPath = Resolve-Compiler
if (-not (Get-SupportedCompilerVersion $compilerPath)) {
    throw "ARSS requires Inno Setup 7.1.0 or later; the selected compiler did not report a supported version."
}

if (-not $DotnetPath) {
    $dotnetCommand = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($dotnetCommand) {
        $DotnetPath = $dotnetCommand.Source
    } else {
        $DotnetPath = Join-Path $env:ProgramFiles "dotnet\dotnet.exe"
    }
}
$DotnetPath = (Resolve-Path -LiteralPath $DotnetPath).Path
# The existing verification scripts invoke dotnet by name.

if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repoRoot "artifacts\installers" }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory)
if ($SkipPublish -and -not $PublishDirectory) {
    throw "-SkipPublish requires an explicit -PublishDirectory."
}
if (-not $PublishDirectory) {
    # A fresh staging directory prevents stale binaries from an earlier SDK or
    # architecture from silently becoming part of a new installer.
    $PublishDirectory = Join-Path $repoRoot "artifacts\installer-publish\$Platform-$([guid]::NewGuid().ToString('N'))"
}
$PublishDirectory = [IO.Path]::GetFullPath($PublishDirectory)
$repoPrefix = $repoRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if (-not $PublishDirectory.StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Publish directory must be inside the repository."
}
$publishPrefix = $PublishDirectory.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar
if ($OutputDirectory.Equals($PublishDirectory, [StringComparison]::OrdinalIgnoreCase) -or
    $OutputDirectory.StartsWith($publishPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Installer output must be outside the publish payload directory."
}

$previousPath = $env:PATH
$env:PATH = "$(Split-Path -Parent $DotnetPath);$env:PATH"
Push-Location $repoRoot
try {
    & (Join-Path $PSScriptRoot "verify-feed-navigation.ps1")
    & (Join-Path $PSScriptRoot "verify-aggregate-feeds.ps1")
    & (Join-Path $PSScriptRoot "verify-guide-details.ps1")
    & (Join-Path $PSScriptRoot "verify-voice-preview.ps1")
    & (Join-Path $PSScriptRoot "verify-build-matrix.ps1") -Platform $Platform -ExpectedRuntimeIdentifier $runtimeIdentifier
    if (-not $SkipPublish) {
        if (Test-Path -LiteralPath $PublishDirectory) {
            throw "A new publish must use a non-existing staging directory. Choose a new -PublishDirectory or omit it."
        }
        $properties = @(
            "-p:Configuration=Release", "-p:Platform=$Platform",
            "-p:AppRuntimeIdentifier=$runtimeIdentifier", "-p:AppSelfContained=true",
            "-p:WindowsPackageType=None", "-p:WindowsAppSDKSelfContained=true"
        )
        & $DotnetPath restore $projectPath --locked-mode @properties
        if ($LASTEXITCODE -ne 0) { throw "Locked Release restore failed ($LASTEXITCODE)." }
        & $DotnetPath publish $projectPath -c Release --no-restore @properties --output $PublishDirectory
        if ($LASTEXITCODE -ne 0) { throw "Release publish failed ($LASTEXITCODE)." }
    }

    & (Join-Path $PSScriptRoot "verify-publish-output.ps1") -PublishDirectory $PublishDirectory -ExpectedPlatform $Platform
    $publishedVersion = (Get-Item -LiteralPath (Join-Path $PublishDirectory "ARSS.exe")).VersionInfo.FileVersion
    if ($publishedVersion -ne $fileVersion) {
        throw "Published ARSS.exe version $publishedVersion does not match ARSS.csproj $fileVersion."
    }
    $runtimeConfig = Get-Content -LiteralPath (Join-Path $PublishDirectory "ARSS.runtimeconfig.json") -Raw | ConvertFrom-Json
    if ($runtimeConfig.runtimeOptions.tfm -ne ($targetFramework -split '-')[0]) {
        throw "Publish output was built for a different target framework."
    }

    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $compilerArguments = @(
        "/Qp", "--no-ide-signtools", "/DAppVersion=$version", "/DAppFileVersion=$fileVersion",
        "/DAppPlatform=$Platform", "/DAppSourceDir=$PublishDirectory",
        "/DAppOutputDir=$OutputDirectory", "/DAppMinimumWindowsVersion=$minimumWindowsVersion",
        (Join-Path $repoRoot "installer\ARSS.iss")
    )
    & $compilerPath @compilerArguments
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed ($LASTEXITCODE)." }

    $installerPath = Join-Path $OutputDirectory "ARSS-$version-$Platform-Setup.exe"
    $installerInfo = Get-Item -LiteralPath $installerPath
    $installerVersionInfo = $installerInfo.VersionInfo
    $installerNumericVersion = "{0}.{1}.{2}.{3}" -f $installerVersionInfo.FileMajorPart,
        $installerVersionInfo.FileMinorPart, $installerVersionInfo.FileBuildPart, $installerVersionInfo.FilePrivatePart
    # Inno reserves padded strings in VERSIONINFO; verify the numeric PE version
    # as well as the visible version strings, without treating padding as a new version.
    if ($installerInfo.Length -le 0 -or $installerNumericVersion -ne $fileVersion -or
        $installerVersionInfo.FileVersion.Trim() -ne $fileVersion -or
        $installerVersionInfo.ProductVersion.Trim() -ne $version) {
        throw "Installer is empty or its version metadata does not match $fileVersion."
    }
    $checksum = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumPath = "$installerPath.sha256"
    [IO.File]::WriteAllText($checksumPath, "$checksum  $($installerInfo.Name)`n", [Text.UTF8Encoding]::new($false))
    Write-Host "Built installer: $installerPath"
    Write-Host "SHA256: $checksum"
    Write-Host "The installer is unsigned unless a separate, trusted code-signing step is applied."
} finally {
    Pop-Location
    $env:PATH = $previousPath
}
