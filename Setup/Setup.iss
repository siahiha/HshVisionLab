#ifndef Work
  #error Run Build-Setup.ps1 to prepare the installation files.
#endif
#define Stage Work + "\setup-payload"
#define Product "HSH Detection Manager"

[Setup]
AppId={{37B58662-3CE9-4398-9041-60F475F43026}
AppName={#Product}
AppVersion={#AppVersion}
AppPublisher=HSH
DefaultDirName={autopf}\HSH\Detection Manager
DefaultGroupName={#Product}
DisableProgramGroupPage=yes
DisableDirPage=no
UsePreviousAppDir=yes
PrivilegesRequired=admin
#ifdef Server2012R2
MinVersion=6.3
#else
MinVersion=10.0
#endif
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
AllowNetworkDrive=no
AllowUNCPath=no
WizardStyle=modern
ShowLanguageDialog=yes
OutputBaseFilename=Setup
Compression=lzma2/fast
SolidCompression=no
CloseApplications=no
RestartApplications=no
UninstallDisplayName={#Product}
UninstallFilesDir={app}\Maintenance
SetupLogging=no
ChangesAssociations=no
SetupMutex=HshDetectionManagerInstallMutex

[Languages]
Name: "fa"; MessagesFile: "{#Work}\Farsi.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
fa.WizardSelectDir=محل نصب
fa.SelectDirDesc=پوشهٔ نصب را انتخاب کنید.
fa.FinishedHeadingLabel=نصب پایان یافت
fa.StatusExtractFiles=در حال نصب…
fa.StatusRunProgram=در حال راه‌اندازی…
fa.StatusUninstalling=در حال حذف %1…
fa.StatusCreateRegistryEntries=در حال ثبت برنامه…
fa.StatusSavingUninstall=در حال تکمیل نصب…
en.StatusCreateRegistryEntries=Registering application...
en.StatusSavingUninstall=Finishing installation...

[CustomMessages]
fa.Options=تنظیمات نصب
en.Options=Installation settings
fa.Port=درگاه محلی (۱ تا ۶۵۵۳۵)
en.Port=Local port (1–65535)
fa.BadPort=یک عدد بین ۱ تا ۶۵۵۳۵ وارد کنید.
en.BadPort=Enter a number from 1 to 65535.
fa.License=فعال‌سازی
en.License=Activation
fa.SelectLicense=فایل مجوز (اختیاری)
en.SelectLicense=License file (optional)
fa.LicenseType=فایل مجوز
en.LicenseType=License file
fa.BadLicense=فایل مجوز را بررسی کنید.
en.BadLicense=Check the selected license file.
fa.Occupied=درگاه در حال استفاده است. درگاه دیگری انتخاب کنید.
en.Occupied=The port is in use. Choose another port.
fa.Unsafe=پوشه‌ای خالی روی دیسک محلی یا مسیر نصب قبلی را انتخاب کنید.
en.Unsafe=Choose an empty local folder or the previous installation folder.
fa.Interrupted=نصب قبلی ناتمام مانده است. با پشتیبانی تماس بگیرید.
en.Interrupted=A previous installation is incomplete. Contact support.
fa.WaitTitle=آماده‌سازی نصب
en.WaitTitle=Preparing to install
fa.WaitHint=لطفاً صبر کنید. این مرحله ممکن است چند دقیقه طول بکشد.
en.WaitHint=Please wait. This may take a few minutes.
fa.PreparingWindows=در حال آماده‌سازی امکانات ویندوز…
en.PreparingWindows=Preparing Windows features…
fa.PreparingFiles=در حال آماده‌سازی فایل‌های برنامه…
en.PreparingFiles=Preparing application files…
fa.Failed=نصب انجام نشد. فضای آزاد، دسترسی به پوشه و تنظیمات قبلی را بررسی کنید.
en.Failed=Installation failed. Check free space, folder permissions and existing settings.
fa.Starting=در حال راه‌اندازی…
en.Starting=Starting the application…
fa.StartFailed=برنامه راه‌اندازی نشد. تنظیمات و درگاه انتخابی را بررسی کنید.
en.StartFailed=The application could not start. Check the settings and port.
fa.Incomplete=نصب کامل نشد
en.Incomplete=Installation incomplete
fa.RemoveFailed=برنامه متوقف نشد. رایانه را راه‌اندازی مجدد کنید و دوباره تلاش کنید.
en.RemoveFailed=Could not stop the application. Restart the computer and try again.
fa.Recovery=بازیابی کامل نشد. با پشتیبانی تماس بگیرید.
en.Recovery=Recovery could not finish. Contact support.
fa.Open=باز کردن برنامه
en.Open=Open application
fa.Activate=نصب انجام شد. برای استفاده از امکانات تشخیص، مجوز معتبر لازم است.
en.Activate=Installation complete. A valid license is required for detection.
fa.Done=نصب با موفقیت انجام شد.
en.Done=Installation completed successfully.
#ifdef Server2012R2
fa.Unsupported=این نسخه از ویندوز پشتیبانی نمی‌شود.
en.Unsupported=This version of Windows is unsupported.
fa.RestartFirst=نصب برنامه هنوز انجام نشده است. پس از راه‌اندازی مجدد سرور، همین فایل نصب را دوباره اجرا کنید.
en.RestartFirst=The application has not been installed yet. Restart the server, then run this installer again.
fa.MissingMedia=امکانات چندرسانه‌ای ویندوز را از رسانهٔ نصب ویندوز فعال کنید و دوباره تلاش کنید.
en.MissingMedia=Enable the Windows media features using the Windows installation media and try again.
fa.MissingLibraries=فایل‌های لازم بارگذاری نشدند. به‌روزرسانی‌های ویندوز را بررسی کنید و دوباره تلاش کنید.
en.MissingLibraries=Required files could not be loaded. Check Windows updates and try again.
#endif

[Files]
Source: "{#Stage}\Maintenance\Maintenance.exe"; DestDir: "{app}\Maintenance"; Flags: ignoreversion
#ifdef Server2012R2
Source: "{#Stage}\Service\*"; Excludes: "Models\*,MediaMTX\*,api-ms-win-*.dll,ucrtbase.dll"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs
Source: "{#Stage}\Service\MediaMTX\*"; DestDir: "{app}\Service\MediaMTX"; MinVersion: 10.0; Flags: ignoreversion
Source: "{#Stage}\Service\ucrtbase.dll"; DestDir: "{app}\Service"; Check: NeedsLocalRuntime; Flags: ignoreversion
Source: "{#Stage}\Service\api-ms-win-*.dll"; DestDir: "{app}\Service"; Check: NeedsLocalRuntime; Flags: ignoreversion
#else
Source: "{#Stage}\Service\*"; Excludes: "Models\*"; DestDir: "{app}\Service"; Flags: ignoreversion recursesubdirs
#endif
Source: "{#Stage}\Service\Models\*"; DestDir: "{app}\Service\Models"; Flags: ignoreversion recursesubdirs nocompression
Source: "{#Stage}\Web\*"; DestDir: "{app}\Web"; Flags: ignoreversion recursesubdirs
; Run the health check before Inno commits its file operation log.
Source: "{#Stage}\Maintenance\files.txt"; DestDir: "{app}\Maintenance"; Flags: ignoreversion; AfterInstall: StartAndCheck

[Icons]
Name: "{commonprograms}\{#Product}"; Filename: "{code:WebUrl}"; Check: CanOpen

[Run]
Filename: "{code:WebUrl}"; Description: "{cm:Open}"; Check: CanOpen; Flags: postinstall shellexec skipifsilent nowait runasoriginaluser

[Code]
var
  PortPage: TInputQueryWizardPage;
  LicensePage: TInputFileWizardPage;
  PreparationPage: TOutputMarqueeProgressWizardPage;
  Port, Helper, Target: String;
  Prepared, ActivationNeeded, StartupVerified: Boolean;
  StartupError: Integer;
#ifdef Server2012R2
  LocalRuntime: Boolean;

function NeedsLocalRuntime: Boolean;
begin
  Result := LocalRuntime;
end;

function InitializeSetup: Boolean;
var
  Version: TWindowsVersion;
begin
  GetWindowsVersionEx(Version);
  Result := (Version.Major >= 10) or
    ((Version.Major = 6) and (Version.Minor = 3) and
     ((Version.ProductType = VER_NT_SERVER) or (Version.ProductType = VER_NT_DOMAIN_CONTROLLER)));
  if not Result then
    SuppressibleMsgBox(CustomMessage('Unsupported'), mbError, MB_OK, IDOK);
end;
#endif

function WebUrl(Param: String): String;
begin
  Result := 'http://127.0.0.1:' + Port + '/';
end;

function CanOpen: Boolean;
begin
  Result := StartupVerified;
end;

procedure InitializeWizard;
begin
  WizardForm.FilenameLabel.Visible := False;
  Port := ExpandConstant('{param:PORT|5080}');
  PortPage := CreateInputQueryPage(wpSelectDir, CustomMessage('Options'), '', '');
  PortPage.Add(CustomMessage('Port'), False);
  PortPage.Values[0] := Port;
  LicensePage := CreateInputFilePage(PortPage.ID, CustomMessage('License'), '', '');
  LicensePage.Add(CustomMessage('SelectLicense'), CustomMessage('LicenseType') + '|*.hshlic', '.hshlic');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := ((PageID = PortPage.ID) and FileExists(AddBackslash(WizardDirValue) + 'Service\config\service-settings.json'))
         or ((PageID = LicensePage.ID) and FileExists(AddBackslash(WizardDirValue) + 'Service\license\license.hshlic'));
end;

function CheckOptions: String;
var
  Number: Integer;
  License: String;
begin
  Result := '';
  Number := StrToIntDef(Trim(PortPage.Values[0]), 0);
  if (Number < 1) or (Number > 65535) then begin
    Result := CustomMessage('BadPort');
    Exit;
  end;
  Port := IntToStr(Number);
  License := LicensePage.Values[0];
  if (License <> '') and ((not FileExists(License)) or (Lowercase(ExtractFileExt(License)) <> '.hshlic')) then
    Result := CustomMessage('BadLicense');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Problem: String;
begin
  Result := True;
  if (CurPageID = PortPage.ID) or (CurPageID = LicensePage.ID) then begin
    Problem := CheckOptions;
    Result := Problem = '';
    if not Result then MsgBox(Problem, mbError, MB_OK);
  end;
end;

function ExecuteTask(Action, Extra: String): Integer;
var
  Code: Integer;
begin
  Result := 30;
  if Exec(Helper, Action + ' "' + Target + '" ' + Extra, '', SW_HIDE, ewWaitUntilTerminated, Code) then Result := Code;
end;

procedure ShowPreparation(const MessageName: String);
begin
  if WizardSilent then Exit;
  if PreparationPage = nil then
    PreparationPage := CreateOutputMarqueeProgressPage(CustomMessage('WaitTitle'), CustomMessage('WaitHint'));
  PreparationPage.SetText(CustomMessage(MessageName), '');
  if WizardForm.CurPageID <> PreparationPage.ID then PreparationPage.Show;
  PreparationPage.Animate;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
  Contents: AnsiString;
#ifdef Server2012R2
  Version: TWindowsVersion;
#endif
begin
  Result := CheckOptions;
  if Result <> '' then Exit;
  Target := ExpandConstant('{app}');
  if Helper = '' then begin
    ExtractTemporaryFile('Maintenance.exe');
    Helper := ExpandConstant('{tmp}\Maintenance.exe');
  end;
  try
#ifdef Server2012R2
    GetWindowsVersionEx(Version);
    if Version.Major < 10 then begin
      ShowPreparation('PreparingWindows');
      Code := ExecuteTask('prerequisites', '');
      case Code of
        0, 11: LocalRuntime := Code = 11;
        3010: begin
          Log('Prerequisites returned 3010. No application files have been installed. Run Setup again after the restart.');
          NeedsRestart := True;
          Result := CustomMessage('RestartFirst');
        end;
        25: Result := CustomMessage('MissingMedia');
        21: Result := CustomMessage('Unsafe');
      else
        Result := CustomMessage('Failed');
      end;
      if Result <> '' then Exit;
    end;
#endif
    ShowPreparation('PreparingFiles');
    Code := ExecuteTask('prepare', Port);
  finally
    { Restore the wizard before showing a restart, retry or error prompt. }
    if PreparationPage <> nil then PreparationPage.Hide;
  end;
  case Code of
    0: begin
      Prepared := True;
      if LoadStringFromFile(ExpandConstant('{tmp}\selected.port'), Contents) then Port := Trim(String(Contents));
    end;
    21: Result := CustomMessage('Unsafe');
    22: Result := CustomMessage('Interrupted');
    23: Result := CustomMessage('Occupied');
  else
    Result := CustomMessage('Failed');
  end;
end;

procedure StartAndCheck;
var
  Code: Integer;
begin
  WizardForm.StatusLabel.Caption := CustomMessage('Starting');
#ifdef Server2012R2
  Code := ExecuteTask('libraries', '');
  if Code <> 0 then begin
    Log('Library check returned ' + IntToStr(Code));
    StartupError := 26;
    Exit;
  end;
#endif
  Code := ExecuteTask('install', '"' + LicensePage.Values[0] + '"');
  Log('Installation and startup check returned ' + IntToStr(Code));
  ActivationNeeded := Code = 10;
  StartupVerified := (Code = 0) or ActivationNeeded;
  if not StartupVerified then begin
    StartupError := Code;
    ExecuteTask('stop', '');
  end;
end;

function StartupFailure: String;
begin
  Result := CustomMessage('StartFailed');
#ifdef Server2012R2
  if StartupError = 26 then Result := CustomMessage('MissingLibraries');
#endif
  if StartupError = 28 then Result := CustomMessage('Recovery');
  Result := Result + ' (' + IntToStr(StartupError) + ')';
end;

function GetCustomSetupExitCode: Integer;
begin
  Result := 0;
  if not StartupVerified then begin
    Result := StartupError;
    if Result <= 0 then Result := 27;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    { Exceptions from file callbacks alone do not set a failure exit code. }
    if not (Prepared and StartupVerified) then begin
      StartupVerified := False;
      if StartupError <= 0 then StartupError := 27;
      if Prepared then begin
        Prepared := False;
        if ExecuteTask('rollback', '') <> 0 then StartupError := 28;
      end;
      Log('Installation incomplete, result ' + IntToStr(StartupError));
      Exit;
    end;
    Prepared := False;
    if ExecuteTask('commit', '') <> 0 then
      SuppressibleMsgBox(CustomMessage('Recovery'), mbError, MB_OK, IDOK);
  end;
end;

procedure CurPageChanged(CurPageID: Integer);
var
  Status: String;
begin
  if CurPageID = wpFinished then begin
    if not StartupVerified then begin
      WizardForm.FinishedHeadingLabel.Caption := CustomMessage('Incomplete');
      WizardForm.FinishedLabel.Caption := StartupFailure;
      Exit;
    end;
    if ActivationNeeded then Status := CustomMessage('Activate') else Status := CustomMessage('Done');
    WizardForm.FinishedLabel.Caption := Status + #13#10 + WebUrl('');
  end;
end;

procedure DeinitializeSetup;
begin
  if Prepared then begin
    if ExecuteTask('rollback', '') <> 0 then
      SuppressibleMsgBox(CustomMessage('Recovery'), mbError, MB_OK, IDOK);
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then begin
    Target := ExpandConstant('{app}');
    Helper := ExpandConstant('{app}\Maintenance\Maintenance.exe');
    if ExecuteTask('remove', '') <> 0 then RaiseException(CustomMessage('RemoveFailed'));
  end;
end;
