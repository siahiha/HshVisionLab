#requires -Version 5.1
[CmdletBinding()]
param(
    [switch] $Apply,
    [switch] $IncludeProjectBuilds
)

$ErrorActionPreference = 'Stop'
$workspaceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$workspacePrefix = $workspaceRoot.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
if (-not (Test-Path -LiteralPath (Join-Path $workspaceRoot 'HshVisionLab.sln') -PathType Leaf)) {
    throw 'Run this tool from its original repository location.'
}

if (-not ('HshMaintenance.WorkspaceCleanup' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'WorkspaceCleanup.cs')
}
function Assert-WorkspacePath([string] $Path) {
    [HshMaintenance.WorkspaceCleanup]::AssertPath($workspaceRoot, $Path)
}

$tracked = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
if (Test-Path -LiteralPath (Join-Path $workspaceRoot '.git')) {
    $trackedNames = & git -c core.fsmonitor=false -C $workspaceRoot ls-files
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine tracked files; no files were deleted.' }
    foreach ($name in $trackedNames) { [void] $tracked.Add([IO.Path]::GetFullPath((Join-Path $workspaceRoot $name))) }
}

$activeDirectories = @(
    Get-Process -ErrorAction SilentlyContinue | ForEach-Object {
        try {
            if ($_.Path -and $_.Path.StartsWith($workspacePrefix, [StringComparison]::OrdinalIgnoreCase)) {
                [IO.Path]::GetDirectoryName($_.Path).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
            }
        } catch { } # Process metadata may be unavailable to a non-elevated caller.
    }
)
$scanRoots = [Collections.Generic.List[object]]::new()
foreach ($name in @('.codex-build', 'artifacts')) {
    $scanRoots.Add([pscustomobject]@{ Path = Join-Path $workspaceRoot $name; Group = $name; ProjectBuild = $false })
}
if ($IncludeProjectBuilds) {
    $projectDirectories = @(Get-ChildItem -LiteralPath $workspaceRoot -Directory | Where-Object { $_.Name -like 'Hsh*' })
    $testsRoot = Join-Path $workspaceRoot 'tests'
    if (Test-Path -LiteralPath $testsRoot) { $projectDirectories += @(Get-ChildItem -LiteralPath $testsRoot -Directory) }
    foreach ($directory in $projectDirectories) {
        if (@(Get-ChildItem -LiteralPath $directory.FullName -Filter '*.csproj' -File).Count -gt 0) {
            $scanRoots.Add([pscustomobject]@{ Path = Join-Path $directory.FullName 'bin'; Group = 'project bin'; ProjectBuild = $true })
        }
    }
}

$plan = [Collections.Generic.List[object]]::new()
$directories = [Collections.Generic.List[string]]::new()
$skippedActive = 0
$skippedLinks = 0
$skippedApplications = 0
foreach ($scan in $scanRoots) {
    if (-not (Test-Path -LiteralPath $scan.Path -PathType Container)) { continue }
    Write-Verbose ('Scanning ' + $scan.Path)
    $scanned = [HshMaintenance.WorkspaceCleanup]::Scan($workspaceRoot, $scan.Path, $scan.Group, $scan.ProjectBuild, $tracked, [string[]] $activeDirectories)
    foreach ($file in $scanned.Files) { $plan.Add($file) }
    foreach ($directory in $scanned.Directories) { $directories.Add($directory) }
    $skippedActive += $scanned.SkippedActive
    $skippedLinks += $scanned.SkippedLinks
    $skippedApplications += $scanned.SkippedApplicationDirectories
}

$deletedBytes = 0L
$deletedFiles = 0
$failedFiles = 0
if ($Apply) {
    foreach ($file in $plan) {
        try {
            Assert-WorkspacePath $file.Path
            [IO.File]::Delete($file.Path)
            $deletedBytes += $file.Bytes
            $deletedFiles++
        } catch {
            $failedFiles++ # Report counts, never private file contents or source URLs.
        }
    }
    foreach ($directory in $directories | Sort-Object Length -Descending) {
        try {
            Assert-WorkspacePath $directory
            # Non-recursive deletion also protects files created after the scan.
            [IO.Directory]::Delete($directory, $false)
        } catch { } # Keep nonempty and locked directories.
    }
}

foreach ($group in $plan | Group-Object Group) {
    [pscustomobject]@{ Kind = 'group'; Name = $group.Name; Files = $group.Count; GiB = [Math]::Round(($group.Group | Measure-Object Bytes -Sum).Sum / 1GB, 3) }
}
[pscustomobject]@{
    Kind = 'summary'; Applied = [bool] $Apply; CandidateFiles = $plan.Count
    DeletedFiles = $deletedFiles; DeletedGiB = [Math]::Round($deletedBytes / 1GB, 3)
    FailedFiles = $failedFiles; SkippedActiveFiles = $skippedActive; SkippedLinks = $skippedLinks
    SkippedApplicationDirectories = $skippedApplications
}
if ($failedFiles -gt 0) { Write-Warning 'Some files were locked or could not be removed. Close build/test processes and rerun the preview.' }
