[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $InnoSetupCompiler
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
$repoRoot = (Resolve-Path -LiteralPath (Split-Path -Parent $PSScriptRoot)).Path
$compilerPath = (Resolve-Path -LiteralPath $InnoSetupCompiler).Path
$scriptPath = Join-Path $repoRoot "installer\ARSS.iss"
$expectedArchitectures = @{ x86 = "x86compatible"; x64 = "x64compatible"; ARM64 = "arm64" }

# Preprocessing validates all architecture branches without installing anything,
# changing user data, launching the application, or compiling fake release builds.
foreach ($platform in @("x86", "x64", "ARM64")) {
    $arguments = @(
        "--preprocess", "/DAppVersion=1.2.3", "/DAppFileVersion=1.2.3.0",
        "/DAppPlatform=$platform", "/DAppSourceDir=$repoRoot\Assets",
        "/DAppOutputDir=$repoRoot\artifacts\test-installers",
        "/DAppMinimumWindowsVersion=10.0.17763", $scriptPath
    )
    $result = (& $compilerPath @arguments | Out-String)
    if ($LASTEXITCODE -ne 0) { throw "Inno preprocessing failed for $platform." }
    foreach ($requiredLine in @(
        'AppId={{69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3}',
        'AppVersion=1.2.3', 'VersionInfoVersion=1.2.3.0',
        'DefaultDirName={localappdata}\Programs\ARSS',
        'PrivilegesRequired=lowest', 'UsePreviousAppDir=yes',
        'AppMutex=Local\ARSS.Installer.69BC88EB-EBFA-4DA7-90D6-4B7370F2ACF3',
        'CloseApplications=no', 'RestartApplications=no',
        "ArchitecturesAllowed=$($expectedArchitectures[$platform])",
        "OutputBaseFilename=ARSS-1.2.3-$platform-Setup",
        'Name: "english"; MessagesFile: "compiler:Default.isl"',
        'Name: "czech"; MessagesFile: "compiler:Languages\Czech.isl"',
        'Name: "{userprograms}\ARSS"; Filename: "{app}\ARSS.exe"; WorkingDir: "{app}"'
    )) {
        if ($result -notmatch "(?m)^$([regex]::Escape($requiredLine))\r?$") {
            throw "$platform is missing the required installer setting: $requiredLine"
        }
    }
    if ($result -match '(?im)^\[(?:InstallDelete|UninstallDelete|Registry)\]' -or
        $result -match '(?im)^PrivilegesRequiredOverridesAllowed=') {
        throw "$platform unexpectedly deletes user data, mutates arbitrary registry keys, or permits elevation."
    }
    # Fully compile the template against small, non-private fixture assets. Output
    # is disabled, so this also checks language/icon directives without creating
    # a misleading or installable test package.
    $compileArguments = @($arguments | Where-Object { $_ -ne "--preprocess" }) + @(
        "--output=no", "--no-compression", "--no-ide-signtools", "--quiet"
    )
    & $compilerPath @compileArguments
    if ($LASTEXITCODE -ne 0) { throw "Inno template compilation failed for $platform." }
    Write-Host "Verified $platform installer compilation, identity, version, architecture, languages, and safe per-user defaults."
}

$missingVersionResult = (& $compilerPath --preprocess $scriptPath 2>&1 | Out-String)
if ($LASTEXITCODE -eq 0 -or $missingVersionResult -notmatch 'AppVersion must be supplied') {
    throw "The installer accepted a build without an explicitly supplied application version."
}
Write-Host "Verified that a missing version fails before compilation."
# The final native invocation was expected to fail. Do not report it as the
# script's exit status in CI after the assertion above has verified that result.
exit 0
