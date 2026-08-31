[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $PublishDirectory,

    [Parameter(Mandatory = $true)]
    [ValidateSet("x86", "x64", "ARM64")]
    [string] $ExpectedPlatform
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Split-Path -Parent $PSScriptRoot)).Path
$publishRoot = (Resolve-Path -LiteralPath $PublishDirectory).Path
$repoPrefix = $repoRoot.TrimEnd([IO.Path]::DirectorySeparatorChar) + [IO.Path]::DirectorySeparatorChar

if (-not $publishRoot.StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Publish directory must be inside the repository."
}

$pdbs = @(Get-ChildItem -LiteralPath $publishRoot -Recurse -File -Filter "*.pdb")
if ($pdbs.Count -ne 0) {
    $relativePdbs = $pdbs | ForEach-Object { $_.FullName.Substring($publishRoot.Length + 1) }
    throw "Release publish contains PDB files: $($relativePdbs -join ', ')."
}

$machineTypes = @{
    x86 = 0x014c
    x64 = 0x8664
    ARM64 = 0xaa64
}

function Get-PeMachine {
    param([Parameter(Mandatory = $true)][string] $Path)

    $stream = [IO.File]::OpenRead($Path)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        try {
            if ($reader.ReadUInt16() -ne 0x5a4d) {
                throw "$Path is not a PE image."
            }
            $stream.Position = 0x3c
            $peOffset = $reader.ReadInt32()
            $stream.Position = $peOffset
            if ($reader.ReadUInt32() -ne 0x00004550) {
                throw "$Path has an invalid PE signature."
            }
            return $reader.ReadUInt16()
        } finally {
            $reader.Dispose()
        }
    } finally {
        $stream.Dispose()
    }
}

$expectedMachine = $machineTypes[$ExpectedPlatform]
foreach ($binaryName in @("ARSS.exe", "coreclr.dll")) {
    $binaryPath = Join-Path $publishRoot $binaryName
    if (-not (Test-Path -LiteralPath $binaryPath -PathType Leaf)) {
        throw "Release publish is missing $binaryName."
    }

    $actualMachine = Get-PeMachine -Path $binaryPath
    if ($actualMachine -ne $expectedMachine) {
        throw ("Expected {0} Machine=0x{1:X4}, got 0x{2:X4}." -f $binaryName, $expectedMachine, $actualMachine)
    }
}

$privateRoots = @($repoRoot)
if ($env:USERPROFILE) {
    $privateRoots += $env:USERPROFILE
}
$privateRoots = @($privateRoots | Sort-Object -Unique)

foreach ($file in Get-ChildItem -LiteralPath $publishRoot -Recurse -File) {
    $bytes = [IO.File]::ReadAllBytes($file.FullName)
    $asciiText = [Text.Encoding]::Latin1.GetString($bytes)
    $utf16Text = [Text.Encoding]::Unicode.GetString($bytes)

    foreach ($privateRoot in $privateRoots) {
        foreach ($needle in @($privateRoot, $privateRoot.Replace("\", "/")) | Sort-Object -Unique) {
            if ($asciiText.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                $utf16Text.IndexOf($needle, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                $relativePath = $file.FullName.Substring($publishRoot.Length + 1)
                throw "Release publish contains a private absolute path in $relativePath."
            }
        }
    }
}

Write-Host ("Verified {0}: no PDB/private paths; ARSS.exe and coreclr.dll Machine=0x{1:X4}" -f $ExpectedPlatform, $expectedMachine)
