#requires -Version 7.2
# Exercise Inno's real PrepareToInstall / AfterInstall / post-install callbacks.
# The fixture has no helper binary, no service, no DISM, no uninstall registration
# and no power to request a reboot. Only a text file is staged as application content.
[CmdletBinding()]
param([string] $Compiler)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$work = Join-Path $root '.codex-build\verify'
if (!$Compiler) { $Compiler = Join-Path $work 'inno\tools\ISCC.exe' }
$parent = Join-Path $work 'test-data'
$test = Join-Path $parent ([Guid]::NewGuid().ToString('N'))
$source = [IO.File]::ReadAllText("$root\Setup\Setup.iss")
$first = $source.IndexOf('procedure ShowPreparation(')
$last = $source.IndexOf('procedure CurPageChanged(')
if ($first -lt 0 -or $last -le $first) { throw 'Missing setup callbacks.' }
$callbacks = $source.Substring($first, $last - $first)
$callbacks = $callbacks.Replace('GetWindowsVersionEx(Version);', 'Version.Major := 6;')
$callbacks = $callbacks.Replace('LicensePage.Values[0]', "''")
# Exercise the interactive wizard page inside a hidden, unprivileged test installer.
# Keep one case on the unmodified silent path.
$callbacks = $callbacks.Replace('if WizardSilent then Exit;',
    "if WizardSilent and (ExpandConstant('{param:WAITUI|0}') <> '1') then Exit;")
$callbacks = $callbacks.Replace('PreparationPage.Animate;', @'
  PreparationPage.Animate;
  if (WizardForm.CurPageID = PreparationPage.ID) and PreparationPage.ProgressBar.Visible and
     (PreparationPage.ProgressBar.Style = npbstMarquee) then Log('fixture-wait=' + MessageName);
'@)
$callbacks = $callbacks.Replace('then PreparationPage.Hide;', @'
  then begin
    PreparationPage.Hide;
    if WizardForm.CurPageID <> PreparationPage.ID then Log('fixture-wait=closed');
  end;
'@)
if ($callbacks -match '(?i)\b(Exec|ShellExec|RestartComputer|RegWrite\w*)\s*\(') {
    throw 'Only the stubbed helper is permitted in the restart fixture.'
}
$fixture = @'
#define Server2012R2
[Setup]
AppName=HSH Test
AppVersion=1
PrivilegesRequired=lowest
DefaultDirName={tmp}\HshTest
UsePreviousAppDir=no
Uninstallable=no
CloseApplications=no
RestartApplications=no
OutputDir=.
OutputBaseFilename=RestartTest
[Files]
Source: "example.txt"; DestDir: "{app}"; AfterInstall: StartAndCheck
[CustomMessages]
WaitTitle=Preparing to install
WaitHint=Please wait. This may take a few minutes.
PreparingWindows=Preparing Windows features...
PreparingFiles=Preparing application files...
RestartFirst=Restart required
MissingMedia=Unavailable
MissingLibraries=Unavailable
Unsafe=Invalid path
Interrupted=Interrupted
Occupied=Busy
Failed=Failed
Starting=Starting
StartFailed=Failed
Recovery=Recovery
Incomplete=Incomplete
[Code]
var
  Target, Helper, Port: String;
  PreparationPage: TOutputMarqueeProgressWizardPage;
  Prepared, StartupVerified, ActivationNeeded, LocalRuntime: Boolean;
  StartupError: Integer;

function CheckOptions: String;
begin
  Result := '';
  Port := '5080';
  Helper := 'stub';
end;
function ExecuteTask(Action, Extra: String): Integer;
begin
  Log('fixture-step=' + Action);
  Result := 0;
  if Action = 'prerequisites' then
    Result := StrToInt(ExpandConstant('{param:RETURN|0}'));
  if (Action = 'libraries') and (ExpandConstant('{param:STARTUP|0}') = '26') then
    Result := 26;
  if Action = 'install' then
    Result := StrToInt(ExpandConstant('{param:STARTUP|0}'));
end;
'@
[void][IO.Directory]::CreateDirectory($test)
try {
    [IO.File]::WriteAllText("$test\example.txt", 'fixture')
    [IO.File]::WriteAllText("$test\RestartTest.iss", $fixture + [Environment]::NewLine + $callbacks)
    & $Compiler /Q "$test\RestartTest.iss"
    if ($LASTEXITCODE) { throw 'Restart fixture compilation failed.' }
    foreach ($case in @(@(3010,0,1),@(25,0,1),@(0,0,1),@(11,10,1),@(0,26,1),@(0,27,1),@(0,0,0))) {
        $code = $case[0]
        $startup = $case[1]
        $waitUi = $case[2]
        $dir = "$test\target-$code-$startup-$waitUi"
        $log = "$test\log-$code-$startup-$waitUi.txt"
        $params = @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/SP-',"/RETURN=$code","/STARTUP=$startup",
            "/WAITUI=$waitUi", ('/DIR="{0}"' -f $dir), ('/LOG="{0}"' -f $log))
        $proc = Start-Process -FilePath "$test\RestartTest.exe" -WindowStyle Hidden -ArgumentList $params -Wait -PassThru
        $events = [IO.File]::ReadAllText($log)
        $copied = Test-Path -LiteralPath "$dir\example.txt"
        if ($events -notmatch 'fixture-step=prerequisites') { throw 'Preflight did not run.' }
        $steps = [regex]::Matches($events, 'fixture-(?:step|wait)=[a-zA-Z]+').Value -join ','
        if ($waitUi) {
            $expected = 'fixture-wait=PreparingWindows,fixture-step=prerequisites,'
            if ($code -in 0,11) { $expected += 'fixture-wait=PreparingFiles,fixture-step=prepare,' }
            if (!$steps.StartsWith($expected + 'fixture-wait=closed')) { throw "Wait page sequence failed. $steps" }
        } elseif ($steps.Contains('fixture-wait=')) { throw 'Silent setup displayed a wait page.' }
        if ($code -in 3010,25) {
            $expectedExit = if ($code -eq 3010) { 8 } else { 7 }
            if ($proc.ExitCode -ne $expectedExit -or $copied -or $events -match 'fixture-step=(prepare|install|commit)') {
                throw "Incorrect preflight result $($proc.ExitCode)."
            }
        } elseif ($startup -eq 26) {
            if ($proc.ExitCode -ne 26 -or $events -match 'fixture-step=(install|commit)' -or $events -notmatch 'fixture-step=rollback') {
                throw 'Missing libraries must abort before service registration.'
            }
        } elseif ($startup -eq 27) {
            if ($proc.ExitCode -ne 27 -or $events -match 'fixture-step=commit' -or $events -notmatch 'fixture-step=stop' -or $events -notmatch 'fixture-step=rollback') {
                $steps = [regex]::Matches($events, 'fixture-step=[a-z]+').Value -join ','
                throw "Unverified startup. Exit $($proc.ExitCode), copied $copied, actions $steps"
            }
        } elseif ($proc.ExitCode -ne 0 -or !$copied -or $events -notmatch 'fixture-step=install' -or $events -notmatch 'fixture-step=commit') {
            throw 'The post-restart path did not complete.'
        }
        Write-Host "PASS prerequisites=$code startup=$startup waitUi=$waitUi exit=$($proc.ExitCode)"
    }
} finally {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($test)) -eq [IO.Path]::GetFullPath($parent) -and
        (Split-Path -Leaf $test) -match '^[a-f0-9]{32}$' -and !(Get-Item -LiteralPath $test).LinkType) {
        Remove-Item -LiteralPath $test -Recurse -Force
    }
}
