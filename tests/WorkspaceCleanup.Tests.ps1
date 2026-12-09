#requires -Version 5.1
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$fixture = Join-Path $repository ('.codex-build/cleanup-safety-' + [Guid]::NewGuid().ToString('N'))
$checks = 0
function Check([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++
}
function Write-Fixture([string] $Relative, [string] $Text = 'fixture') {
    $path = Join-Path $fixture $Relative
    [void] [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
    [IO.File]::WriteAllText($path, $Text)
}

try {
    Write-Fixture 'HshVisionLab.sln'
    Write-Fixture 'HshExample/HshExample.csproj'
    Write-Fixture 'HshDetectionEngin.Tools/placeholder'
    Copy-Item -LiteralPath (Join-Path $repository 'HshDetectionEngin.Tools/Clean-Workspace.ps1') -Destination (Join-Path $fixture 'HshDetectionEngin.Tools/Clean-Workspace.ps1')
    Copy-Item -LiteralPath (Join-Path $repository 'HshDetectionEngin.Tools/WorkspaceCleanup.cs') -Destination (Join-Path $fixture 'HshDetectionEngin.Tools/WorkspaceCleanup.cs')
    $remove = @(
        '.codex-build/old/Models/Palm/model.hshmodel',
        '.codex-build/old/runtimes/ios/native/package.zip',
        '.codex-build/old/bin/Debug/generated.dll',
        '.codex-build/old/test-data/0123456789abcdef0123456789abcdef/database/events.db',
        '.codex-build/old/test-data/0123456789abcdef0123456789abcdef/media/frame.jpg',
        '.codex-build/env/pyvenv.cfg', '.codex-build/env/Lib/module.py',
        'artifacts/check/windows/app.dll', 'artifacts/check/obj/project.assets.json',
        'HshExample/bin/Release/app.dll', 'HshExample/bin/Release/Models/Palm/model.hshmodel'
    )
    $preserve = @(
        'HshExample/Models/original.hshmodel', 'HshExample/bin/Debug/database/events.db',
        'HshExample/bin/Debug/database/backups/events.db', 'HshExample/bin/Debug/media/frame.jpg',
        'HshExample/bin/Debug/config/parking.json', 'HshExample/bin/Debug/license/license.hshlic',
        'HshExample/bin/Debug/settings.json', 'HshExample/bin/Debug/identity-database.db',
        'HshExample/bin/Debug/desktop-events.json', 'HshExample/bin/Debug/archive.zip',
        'HshExample/bin/Debug/test-results/cooldown-audit.json',
        'HshExample/bin/Debug/ui-language.txt', 'HshExample/bin/Debug/custom-preferences.json',
        'HshExample/bin/Debug/custom.sqlite-wal',
        'HshExample/bin/Debug/app.dll', 'HshExample/bin/Debug/Models/Palm/model.hshmodel',
        '.codex-build/old/Program.cs', '.codex-build/old/report.json',
        '.codex-build/old/test-data/0123456789abcdef0123456789abcdef/results.json',
        'artifacts/benchmark/Program.cs', 'artifacts/benchmark/results.csv',
        'artifacts/benchmark/report.json', 'artifacts/review/screenshot.png',
        'artifacts/check/test-data/not-a-run-id/database/events.db', 'third_party/required.exe'
    )
    foreach ($path in $remove + $preserve) { Write-Fixture $path }
    Write-Fixture 'outside/valuable.dll'
    $junction = Join-Path $fixture 'artifacts/junction'
    $junctionCreated = $false
    try {
        [void] (New-Item -ItemType Junction -Path $junction -Target (Join-Path $fixture 'outside'))
        $junctionCreated = $true
    } catch {
        [Console]::WriteLine('SKIP: directory junction creation is unavailable in this environment.')
    }
    $tool = Join-Path $fixture 'HshDetectionEngin.Tools/Clean-Workspace.ps1'
    $preview = @(& $tool -IncludeProjectBuilds)
    Check (-not ($preview | Where-Object Kind -eq 'summary').Applied) 'Preview must not apply changes.'
    foreach ($path in $remove + $preserve) { Check (Test-Path -LiteralPath (Join-Path $fixture $path)) 'Preview changed a file.' }
    $result = @(& $tool -Apply -IncludeProjectBuilds)
    Check (($result | Where-Object Kind -eq 'summary').FailedFiles -eq 0) 'Cleanup reported a failure.'
    foreach ($path in $remove) { Check (-not (Test-Path -LiteralPath (Join-Path $fixture $path))) 'A generated fixture was not deleted.' }
    foreach ($path in $preserve) { Check ([IO.File]::ReadAllText((Join-Path $fixture $path)) -eq 'fixture') 'A protected fixture was changed.' }
    if ($junctionCreated) { Check ([IO.File]::ReadAllText((Join-Path $fixture 'outside/valuable.dll')) -eq 'fixture') 'Cleanup followed a directory junction.' }
    $again = @(& $tool -Apply -IncludeProjectBuilds)
    Check (($again | Where-Object Kind -eq 'summary').DeletedFiles -eq 0) 'A second cleanup should have no work.'
    [Console]::WriteLine("PASS: $checks workspace cleanup safety checks.")
}
finally {
    $prefix = [IO.Path]::GetFullPath((Join-Path $repository '.codex-build')).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $resolved = [IO.Path]::GetFullPath($fixture)
    if (-not $resolved.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid fixture cleanup path.' }
    if (Test-Path -LiteralPath $resolved) { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
