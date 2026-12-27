#requires -Version 7.2
[CmdletBinding()]
param([switch]$Server2012R2)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root '.codex-build\verify'
$stage = Join-Path $work 'setup-payload'
$testRoot = Join-Path $work 'test-data'
$test = Join-Path $testRoot ([Guid]::NewGuid().ToString('N'))
$service = Join-Path $test 'Service'
$helper = Join-Path $test 'TestMaintenance.exe'
$process = $null
function Assert-Setup([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw $Message }
}
function Get-TestPort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try { $listener.Start(); return $listener.LocalEndpoint.Port }
    finally { $listener.Stop() }
}
function Start-TestHost([bool] $WithWeb) {
    $info = [Diagnostics.ProcessStartInfo]::new("$service\HshDetectionService.exe")
    $info.WorkingDirectory = $service
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    if ($WithWeb) { $info.ArgumentList.Add('--installed-web=true') }
    $proc = [Diagnostics.Process]::Start($info)
    $proc.BeginOutputReadLine()
    $script:errors = $proc.StandardError.ReadToEndAsync()
    return $proc
}
function Stop-TestHost($Process) {
    if ($null -ne $Process) {
        if (!$Process.HasExited) { $Process.Kill($true); $Process.WaitForExit() }
        $Process.Dispose()
    }
}
function Get-TestPage([string]$Path) {
    Invoke-WebRequest -Uri ($base + $Path) -NoProxy -TimeoutSec 6 -SkipHttpErrorCheck
}

$items = Get-Content -LiteralPath "$stage\Maintenance\files.txt"
Assert-Setup ($items.Count -gt 100) 'Empty manifest.'
Assert-Setup (!($items -match '(?i)\.(apk|hshlic|db|key|pem|crt|pfx|onnx|config)$|HshVisionLab|LicenseIssuer|LicenseRequest|AndroidUi|^Service\\(media|config|license|database|logs)\\')) 'Unexpected customer data or product.'
Assert-Setup (@($items -match '\.hshmodel$').Count -ge 31) 'Incomplete package list.'
if ($Server2012R2) {
    foreach ($dll in 'ucrtbase.dll','api-ms-win-crt-runtime-l1-1-0.dll','vcruntime140.dll','vcruntime140_1.dll','msvcp140.dll','concrt140.dll') {
        Assert-Setup ("Service\$dll" -in $items) "Missing runtime file $dll"
    }
}
foreach ($rel in $items) {
    Assert-Setup (Test-Path -LiteralPath "$stage\$rel" -PathType Leaf) 'Payload entry missing.'
}
[void][IO.Directory]::CreateDirectory($test)
try {
    Copy-Item -LiteralPath "$stage\Web" -Destination $test -Recurse
    [void][IO.Directory]::CreateDirectory($service)
    foreach ($entry in Get-ChildItem -LiteralPath "$stage\Service") {
        # Model the offline 6.3 file selection, without modifying this computer's Windows features.
        if ($Server2012R2 -and $entry.Name -eq 'MediaMTX') { continue }
        Copy-Item -LiteralPath $entry.FullName -Destination $service -Recurse
    }
    if ($Server2012R2) {
        & "$stage\Maintenance\Maintenance.exe" libraries $test
        Assert-Setup ($LASTEXITCODE -eq 0) 'Native dependencies could not be loaded.'
    }
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    & $csc /nologo /target:exe /define:TEST /platform:x64 /codepage:65001 "/out:$helper" /r:System.ServiceProcess.dll /r:System.Web.Extensions.dll "$root\Setup\Maintenance.cs"
    Assert-Setup ($LASTEXITCODE -eq 0) 'Test helper failed to build.'
    $port = Get-TestPort
    $base = "http://127.0.0.1:$port"
    & $helper stage-test $test $port
    Assert-Setup ($LASTEXITCODE -eq 0) 'Data initialization failed.'
    $config = "$service\config\service-settings.json"
    $before = (Get-FileHash -LiteralPath $config).Hash
    [IO.File]::WriteAllText("$service\media\keep.txt", 'preserve')
    & $helper stage-test $test (Get-TestPort)
    Assert-Setup ($LASTEXITCODE -eq 0 -and $before -eq (Get-FileHash -LiteralPath $config).Hash) 'Existing settings changed.'
    Assert-Setup (Test-Path -LiteralPath "$service\media\keep.txt") 'Existing media lost.'
    if ($Server2012R2) {
        Assert-Setup (!(Test-Path -LiteralPath "$service\MediaMTX")) 'Unsupported gateway was initialized.'
    }
    $process = Start-TestHost $true
    for ($i=0; $i -lt 30; $i++) {
        if ($process.HasExited) {
            $types = [Regex]::Matches($script:errors.Result, '[\w.]+Exception\b').Value | Select-Object -Unique
            throw "Service exited with code $($process.ExitCode) ($types)."
        }
        try {
            if ((Get-TestPage '/health/live').StatusCode -eq 200) { break }
        } catch { if ($i -eq 29) { throw $_.Exception.GetType().Name } }
        Start-Sleep -Milliseconds 500
    }
    foreach ($path in '/health/live','/','/api/v1/service/status','/health/ready') {
        $status = (Get-TestPage $path).StatusCode
        Write-Host "$path HTTP $status"
    }
    & "$stage\Maintenance\Maintenance.exe" probe $test $port
    Assert-Setup ($LASTEXITCODE -eq 10 -and !$process.HasExited) "Expected a live web app with activation pending. Probe returned $LASTEXITCODE."
    $index = Get-TestPage '/'
    Assert-Setup ($index.StatusCode -eq 200 -and $index.Content.Contains('id="root"')) 'Web entry point unavailable.'
    foreach ($path in '/cameras','/parking','/events/123','/settings') {
        $page = Get-TestPage $path
        Assert-Setup ($page.StatusCode -eq 200 -and $page.Content -eq $index.Content) 'Direct navigation failed.'
    }
    foreach ($name in Get-ChildItem -LiteralPath "$test\Web\assets" -File) {
        $asset = Get-TestPage ('/assets/' + $name.Name)
        Assert-Setup ($asset.StatusCode -eq 200 -and $asset.RawContentLength -eq $name.Length) 'Asset download failed.'
    }
    foreach ($path in '/api/unknown','/health/unknown','/hubs/missing','/assets/missing.js','/config/service-settings.json','/database/events.db','/license/license.hshlic','/Service/config/service-settings.json') {
        Assert-Setup ((Get-TestPage $path).StatusCode -eq 404) 'Unexpected file or endpoint exposed.'
    }
    foreach ($path in 'database\events.db','database\identity-database.db','database\backups','media\event-artifacts','media\rejected-plate-artifacts','media\parking') {
        Assert-Setup (Test-Path -LiteralPath "$service\$path") 'A required data path was not created beside the service.'
    }
    Stop-TestHost $process
    $process = $null
    $process = Start-TestHost $false
    $ready = $false
    for ($i=0; $i -lt 30; $i++) {
        if ($process.HasExited) { break }
        try { $ready = (Get-TestPage '/health/live').StatusCode -eq 200 } catch {}
        if ($ready) { break }
        Start-Sleep -Milliseconds 500
    }
    Assert-Setup ($ready -and !(Get-TestPage '/').Content.Contains('id="root"')) 'Standalone service behavior changed.'
    Stop-TestHost $process
    $process = $null

    # Test the transaction on disposable fixtures. TEST excludes SCM and Windows ACL changes.
    $target = Join-Path $test 'Upgrade fixture'
    $port = Get-TestPort
    & $helper prepare $target $port
    Assert-Setup ($LASTEXITCODE -eq 0) 'Initial preparation failed.'
    [void][IO.Directory]::CreateDirectory("$target\Service")
    if ($Server2012R2) {
        & "$stage\Maintenance\Maintenance.exe" libraries $target
        Assert-Setup ($LASTEXITCODE -eq 26) 'The installer did not reject incomplete native libraries.'
    }
    [void][IO.Directory]::CreateDirectory("$target\Service\MediaMTX")
    [void][IO.Directory]::CreateDirectory("$target\Web")
    & $helper stage-test $target $port
    Assert-Setup ($LASTEXITCODE -eq 0) 'Fixture initialization failed.'
    & $helper commit $target
    Assert-Setup ($LASTEXITCODE -eq 0) 'First install could not be committed.'
    $files = "$target\Maintenance\files.txt"
    $fixtureDb = "$target\Service\database\events.db"
    $fixturePhoto = "$target\Service\media\event-artifacts\photo.txt"
    $fixtureLicense = "$target\Service\license\license.hshlic"
    $fixtureWeb = "$target\Web\index.html"
    [IO.File]::WriteAllText($files, 'Web\index.html')
    foreach ($file in $fixtureWeb,$fixtureDb,$fixturePhoto,$fixtureLicense) { [IO.File]::WriteAllText($file, 'original') }
    & $helper prepare $target (Get-TestPort)
    Assert-Setup ($LASTEXITCODE -eq 0 -and [IO.File]::ReadAllText("$test\selected.port") -eq "$port") 'Configured port was lost.'
    Assert-Setup (!(Test-Path -LiteralPath $fixtureWeb)) 'Existing application was not staged for rollback.'
    [IO.File]::WriteAllText("$target\Maintenance\pending\attempt", '')
    foreach ($file in $fixtureWeb,$fixtureDb) { [IO.File]::WriteAllText($file, 'changed') }
    & $helper rollback $target
    Assert-Setup ($LASTEXITCODE -eq 0) 'Rollback failed.'
    foreach ($file in $fixtureWeb,$fixtureDb,$fixturePhoto,$fixtureLicense) {
        Assert-Setup ([IO.File]::ReadAllText($file) -eq 'original') 'Rollback did not restore expected data.'
    }
    & $helper prepare $target $port
    Assert-Setup ($LASTEXITCODE -eq 0) 'Upgrade preparation failed.'
    [IO.File]::WriteAllText($fixtureWeb, 'updated')
    [IO.File]::WriteAllText($files, 'Web\index.html')
    & $helper commit $target
    Assert-Setup ($LASTEXITCODE -eq 0 -and [IO.File]::ReadAllText($fixtureWeb) -eq 'updated') 'Upgrade failed.'
    foreach ($file in $fixtureDb,$fixturePhoto,$fixtureLicense,"$target\Maintenance\previous\database\events.db") {
        Assert-Setup ([IO.File]::ReadAllText($file) -eq 'original') 'Upgrade did not preserve data.'
    }
    & $helper prepare "$target\Web" $port
    Assert-Setup ($LASTEXITCODE -eq 21) 'Unrelated non-empty folder accepted.'
    Write-Host 'PASS: payload, activation, UI, assets, routes, API boundaries, data paths, standalone service, upgrade and rollback.'
} finally {
    Stop-TestHost $process
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($test)) -eq [IO.Path]::GetFullPath($testRoot) -and
        (Split-Path -Leaf $test) -match '^[a-f0-9]{32}$' -and !(Get-Item -LiteralPath $test).LinkType) {
        Remove-Item -LiteralPath $test -Recurse -Force
    }
}
