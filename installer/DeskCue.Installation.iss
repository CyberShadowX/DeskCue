[Code]
const
  DeskCueProductAppId = '{F90973DE-39B2-508A-8DEC-088C53758F37}';
  DeskCueLegacyExeName = 'DeskCue.exe';
  DeskCueUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{F90973DE-39B2-508A-8DEC-088C53758F37}_is1';
  DeskCueWowUninstallKey = 'Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\{F90973DE-39B2-508A-8DEC-088C53758F37}_is1';
  DeskCueInstallStateKey = 'Software\DeskCue\DirectInstall';
  DeskCueSharedWidgetExtension = 'Software\Classes\.dbxwidget';
  DeskCueWidgetProgId = 'DeskCue.WidgetPackage';
  DeskCueInstallStartupRunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  DeskCueInstallWowStartupRunKey = 'Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run';
  DeskCueInstallStartupTaskPrefix = 'DeskCue User Startup';
  DeskCueProcessTerminateAccess = $0001;
  DeskCueProcessQueryLimitedInfoAccess = $1000;
  DeskCueProcessSynchronizeAccess = $00100000;
  DeskCueProcessStillActiveExitCode = 259;
  DeskCueProcessWaitTimeoutMs = 5000;
  DeskCuePidBufferCapacity = 8192;

type
  TDeskCuePidBuffer = record
    Ids: array[0..8191] of Cardinal;
  end;

var
  InstalledProxyCheckFailed: Boolean;
  InstalledProxyFailure: string;
  DirectInstallUpgrade: Boolean;
  AutomaticUpdate: Boolean;
  ExistingInstallPath: string;
  ExistingInstallCount: Integer;
  ExistingInstallCandidates: string;
  RunningUnregisteredProcessPaths: TArrayOfString;
  PendingPerUserMigrationSourcePath: string;
  PendingPerUserMigrationAutoStart: Boolean;
  PendingPerUserMigrationOptOut: Boolean;

function K32EnumProcesses(var lpidProcess: TDeskCuePidBuffer; cb: Cardinal; var lpcbNeeded: Cardinal): Cardinal;
  external 'K32EnumProcesses@kernel32.dll stdcall';
function OpenProcess(dwDesiredAccess: Cardinal; bInheritHandle: Cardinal; dwProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function QueryFullProcessImageNameW(hProcess: THandle; dwFlags: Cardinal; lpExeName: string; var lpdwSize: Cardinal): Cardinal;
  external 'QueryFullProcessImageNameW@kernel32.dll stdcall';
function GetExitCodeProcess(hProcess: THandle; var lpExitCode: Cardinal): Cardinal;
  external 'GetExitCodeProcess@kernel32.dll stdcall';
function TerminateProcess(hProcess: THandle; uExitCode: Cardinal): Cardinal;
  external 'TerminateProcess@kernel32.dll stdcall';
function WaitForSingleObject(hHandle: THandle; dwMilliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): Cardinal;
  external 'CloseHandle@kernel32.dll stdcall';
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function GetFileAttributesW(lpFileName: string): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function IsPathReparsePoint(Path: string): Boolean;
var
  Attrs: Cardinal;
begin
  Result := False;
  if Trim(Path) = '' then
    Exit;
  Attrs := GetFileAttributesW(Path);
  if Attrs = $FFFFFFFF then
    Exit;
  Result := (Attrs and $0400) <> 0;
end;

function NormalizeDirPath(Path: string): string;
var
  TrimmedPath: string;
begin
  TrimmedPath := Trim(Path);
  if TrimmedPath = '' then
  begin
    Result := '';
    Exit;
  end;

  if Pos('{', TrimmedPath) > 0 then
  begin
    try
      TrimmedPath := ExpandConstant(TrimmedPath);
    except
      Log('DeskCue preserved literal brace path without constant expansion: ' + TrimmedPath);
    end;
  end;

  Result := RemoveBackslashUnlessRoot(TrimmedPath);
end;

function SameInstallPath(LeftPath: string; RightPath: string): Boolean;
begin
  Result := CompareText(NormalizeDirPath(LeftPath), NormalizeDirPath(RightPath)) = 0;
end;

function IsDirectoryWithinRoot(Path: string; RootPath: string): Boolean;
var
  NormalizedPath: string;
  NormalizedRoot: string;
  RootPrefix: string;
begin
  Result := False;
  NormalizedPath := NormalizeDirPath(Path);
  NormalizedRoot := NormalizeDirPath(RootPath);
  if (NormalizedPath = '') or (NormalizedRoot = '') then
    Exit;

  if CompareText(NormalizedPath, NormalizedRoot) = 0 then
  begin
    Result := True;
    Exit;
  end;

  RootPrefix := AddBackslash(NormalizedRoot);
  Result :=
    (Length(NormalizedPath) > Length(RootPrefix)) and
    (CompareText(Copy(NormalizedPath, 1, Length(RootPrefix)), RootPrefix) = 0);
end;

function ExtractExecutablePath(CommandLine: string): string;
var
  RemainingText: string;
  EndPosition: Integer;
begin
  Result := '';
  CommandLine := Trim(CommandLine);
  if CommandLine = '' then
    Exit;

  if Copy(CommandLine, 1, 1) = '"' then
  begin
    RemainingText := Copy(CommandLine, 2, MaxInt);
    EndPosition := Pos('"', RemainingText);
    if EndPosition > 0 then
      Result := Copy(RemainingText, 1, EndPosition - 1);
    Exit;
  end;

  if FileExists(CommandLine) then
  begin
    Result := CommandLine;
    Exit;
  end;

  EndPosition := Pos(' ', CommandLine);
  if EndPosition > 0 then
    Result := Copy(CommandLine, 1, EndPosition - 1)
  else
    Result := CommandLine;
end;

function UnquoteExecutablePath(RawPath: string): string;
begin
  Result := Trim(RawPath);
  if (Length(Result) >= 2) and
     (Copy(Result, 1, 1) = '"') and
     (Copy(Result, Length(Result), 1) = '"') then
    Result := Trim(Copy(Result, 2, Length(Result) - 2))
  else if Copy(Result, 1, 1) = '"' then
    Result := ExtractExecutablePath(Result);
end;

function TryQueryProcessExecutablePath(ProcessId: Cardinal; var ExecutablePath: string): Boolean;
var
  ProcessHandle: THandle;
  Buffer: string;
  CharCount: Cardinal;
begin
  Result := False;
  ExecutablePath := '';
  if ProcessId = 0 then
    Exit;

  ProcessHandle := OpenProcess(DeskCueProcessQueryLimitedInfoAccess, 0, ProcessId);
  if ProcessHandle = 0 then
    Exit;

  try
    SetLength(Buffer, 4096);
    CharCount := Length(Buffer);
    if (QueryFullProcessImageNameW(ProcessHandle, 0, Buffer, CharCount) <> 0) and (CharCount > 0) then
    begin
      ExecutablePath := Copy(Buffer, 1, Integer(CharCount));
      Result := True;
    end;
  finally
    CloseHandle(ProcessHandle);
  end;
end;

function IsProcessStillActive(ProcessId: Cardinal): Boolean;
var
  ProcessHandle: THandle;
  ExitCode: Cardinal;
begin
  Result := False;
  if ProcessId = 0 then
    Exit;

  ProcessHandle := OpenProcess(DeskCueProcessQueryLimitedInfoAccess, 0, ProcessId);
  if ProcessHandle = 0 then
    Exit;

  try
    Result :=
      (GetExitCodeProcess(ProcessHandle, ExitCode) <> 0) and
      (ExitCode = DeskCueProcessStillActiveExitCode);
  finally
    CloseHandle(ProcessHandle);
  end;
end;

function IsManagedDeskCueProcessName(FileName: string): Boolean;
begin
  Result :=
    (CompareText(FileName, DeskCueLegacyExeName) = 0) or
    (CompareText(FileName, 'DeskCue.Settings.exe') = 0) or
    (CompareText(FileName, 'DeskCue.ThumbnailProxy.exe') = 0) or
    (CompareText(FileName, 'DeskCue.UIAccess.exe') = 0) or
    (CompareText(FileName, 'RestartAgent.exe') = 0);
end;

function IsDeskCueInstallPath(Path: string): Boolean;
var
  NormalizedPath: string;
begin
  NormalizedPath := NormalizeDirPath(Path);
  Result :=
    (NormalizedPath <> '') and
    DirExists(NormalizedPath) and
    FileExists(AddBackslash(NormalizedPath) + DeskCueLegacyExeName);
end;

function IsRegisteredDeskCueInstallPath(Path: string): Boolean;
var
  NormalizedPath: string;
begin
  NormalizedPath := NormalizeDirPath(Path);
  Result :=
    (NormalizedPath <> '') and
    DirExists(NormalizedPath) and
    (IsDeskCueInstallPath(NormalizedPath) or
     FileExists(AddBackslash(NormalizedPath) + 'DeskCue.Updater.exe') or
     FileExists(AddBackslash(NormalizedPath) + 'DeskCue.runtimeconfig.json'));
end;

function GetUsersRootPath: string;
var
  PublicProfilePath: string;
  CurrentProfilePath: string;
  CandidateRoot: string;
begin
  Result := '';
  CandidateRoot := '';
  PublicProfilePath := NormalizeDirPath(ExpandConstant('{%PUBLIC}'));
  if PublicProfilePath <> '' then
    CandidateRoot := NormalizeDirPath(ExtractFileDir(PublicProfilePath));

  if (CandidateRoot = '') or
     (CompareText(RemoveBackslashUnlessRoot(ExtractFileDrive(CandidateRoot)), CandidateRoot) = 0) then
  begin
    CurrentProfilePath := NormalizeDirPath(ExpandConstant('{%USERPROFILE}'));
    if CurrentProfilePath <> '' then
      CandidateRoot := NormalizeDirPath(ExtractFileDir(CurrentProfilePath));
  end;

  if (CandidateRoot <> '') and
     (CompareText(RemoveBackslashUnlessRoot(ExtractFileDrive(CandidateRoot)), CandidateRoot) <> 0) and
     (not IsDirectoryWithinRoot(CandidateRoot, ExpandConstant('{win}'))) and
     (not SameInstallPath(CandidateRoot, ExpandConstant('{commonpf}'))) and
     (not SameInstallPath(CandidateRoot, ExpandConstant('{commonpf32}'))) and
     (not SameInstallPath(CandidateRoot, ExpandConstant('{commonappdata}'))) then
    Result := CandidateRoot;
end;

function IsSharedOrTemplateProfileDirName(FolderName: string): Boolean;
begin
  Result :=
    (FolderName = '') or
    (FolderName = '.') or
    (FolderName = '..') or
    (CompareText(FolderName, 'Public') = 0) or
    (CompareText(FolderName, 'Default') = 0) or
    (CompareText(FolderName, 'Default User') = 0) or
    (CompareText(FolderName, 'All Users') = 0);
end;

function TryGetUserProfileRootForPath(CandidatePath: string; var ProfileRoot: string): Boolean;
var
  NormalizedPath: string;
  UsersRoot: string;
  PublicRoot: string;
  RelativePath: string;
  AccountFolder: string;
  SlashPosition: Integer;
begin
  Result := False;
  ProfileRoot := '';
  NormalizedPath := NormalizeDirPath(CandidatePath);
  UsersRoot := GetUsersRootPath;
  if (NormalizedPath = '') or (UsersRoot = '') then
    Exit;

  PublicRoot := NormalizeDirPath(ExpandConstant('{%PUBLIC}'));
  if (PublicRoot <> '') and IsDirectoryWithinRoot(NormalizedPath, PublicRoot) then
    Exit;

  if SameInstallPath(NormalizedPath, UsersRoot) or
     (not IsDirectoryWithinRoot(NormalizedPath, UsersRoot)) then
    Exit;

  RelativePath := Copy(NormalizedPath, Length(AddBackslash(UsersRoot)) + 1, MaxInt);
  SlashPosition := Pos('\', RelativePath);
  if SlashPosition > 0 then
    AccountFolder := Copy(RelativePath, 1, SlashPosition - 1)
  else
    AccountFolder := RelativePath;

  if IsSharedOrTemplateProfileDirName(AccountFolder) then
    Exit;

  ProfileRoot := AddBackslash(UsersRoot) + AccountFolder;
  Result := True;
end;

function IsPerUserProfileInstallPath(CandidatePath: string): Boolean;
var
  ProfileRoot: string;
  CurrentProfilePath: string;
begin
  CurrentProfilePath := NormalizeDirPath(ExpandConstant('{%USERPROFILE}'));
  Result :=
    IsDirectoryWithinRoot(CandidatePath, ExpandConstant('{localappdata}')) or
    IsDirectoryWithinRoot(CandidatePath, ExpandConstant('{userappdata}')) or
    ((CurrentProfilePath <> '') and
     (not IsDirectoryWithinRoot(CurrentProfilePath, ExpandConstant('{win}'))) and
     IsDirectoryWithinRoot(CandidatePath, CurrentProfilePath)) or
    TryGetUserProfileRootForPath(CandidatePath, ProfileRoot);
end;

function IsOtherUserProfileInstallPath(CandidatePath: string): Boolean;
var
  ProfileRoot: string;
  CurrentProfilePath: string;
begin
  Result := False;
  CurrentProfilePath := NormalizeDirPath(ExpandConstant('{%USERPROFILE}'));
  if (CurrentProfilePath = '') or IsDirectoryWithinRoot(CurrentProfilePath, ExpandConstant('{win}')) then
    Exit;

  if TryGetUserProfileRootForPath(CandidatePath, ProfileRoot) then
    Result := not SameInstallPath(ProfileRoot, CurrentProfilePath);
end;

function PathContainsSegment(UpperBoundedPath: string; Segment: string): Boolean;
begin
  Result := Pos(Uppercase(Segment), UpperBoundedPath) > 0;
end;

function IsExcludedHeuristicInstallPath(Path: string): Boolean;
var
  NormalizedPath: string;
  UpperBoundedPath: string;
  TempRoot: string;
  SetupTempRoot: string;
begin
  Result := False;
  NormalizedPath := NormalizeDirPath(Path);
  if NormalizedPath = '' then
  begin
    Result := True;
    Exit;
  end;

  if (not IsAdminInstallMode) and IsOtherUserProfileInstallPath(NormalizedPath) then
  begin
    Result := True;
    Exit;
  end;

  UpperBoundedPath := Uppercase(AddBackslash(NormalizedPath));

  // Exclude Microsoft Store / MSIX package and execution alias directories.
  if IsDirectoryWithinRoot(NormalizedPath, ExpandConstant('{commonpf}\WindowsApps')) or
     IsDirectoryWithinRoot(NormalizedPath, ExpandConstant('{localappdata}\Microsoft\WindowsApps')) or
     PathContainsSegment(UpperBoundedPath, '\WINDOWSAPPS\') then
  begin
    Result := True;
    Exit;
  end;

  // Exclude temporary directories and DeskCue self-update staging folders.
  TempRoot := NormalizeDirPath(ExpandConstant('{%TEMP}'));
  if (TempRoot <> '') and IsDirectoryWithinRoot(NormalizedPath, TempRoot) then
  begin
    Result := True;
    Exit;
  end;

  SetupTempRoot := '';
  if not IsUninstaller then
  begin
    try
      SetupTempRoot := NormalizeDirPath(ExpandConstant('{tmp}'));
    except
      SetupTempRoot := '';
    end;
  end;
  if (SetupTempRoot <> '') and IsDirectoryWithinRoot(NormalizedPath, SetupTempRoot) then
  begin
    Result := True;
    Exit;
  end;

  if PathContainsSegment(UpperBoundedPath, '\APPDATA\LOCAL\TEMP\') or
     PathContainsSegment(UpperBoundedPath, '\APPDATA\LOCAL\DESKCUE\UPDATES\') then
  begin
    Result := True;
    Exit;
  end;

  // Exclude repository build and packaging output directories.
  if PathContainsSegment(UpperBoundedPath, '\BIN\DEBUG\') or
     PathContainsSegment(UpperBoundedPath, '\BIN\RELEASE\') or
     PathContainsSegment(UpperBoundedPath, '\.ARTIFACTS\') or
     PathContainsSegment(UpperBoundedPath, '\ARTIFACTS\') or
     PathContainsSegment(UpperBoundedPath, '\APPPACKAGES\') then
  begin
    Result := True;
    Exit;
  end;
end;

function InstallCandidateListContains(Path: string): Boolean;
var
  Needle: string;
  Haystack: string;
begin
  Needle := Uppercase(#13#10 + NormalizeDirPath(Path) + #13#10);
  Haystack := Uppercase(#13#10 + ExistingInstallCandidates + #13#10);
  Result := Pos(Needle, Haystack) > 0;
end;

procedure AddInstallCandidate(Path: string; Source: string; RequireExecutable: Boolean);
var
  NormalizedPath: string;
begin
  NormalizedPath := NormalizeDirPath(Path);
  if (NormalizedPath = '') or InstallCandidateListContains(NormalizedPath) then
    Exit;

  if RequireExecutable then
  begin
    if not IsDeskCueInstallPath(NormalizedPath) then
      Exit;
  end
  else if not IsRegisteredDeskCueInstallPath(NormalizedPath) then
    Exit;

  if ExistingInstallCandidates = '' then
    ExistingInstallCandidates := NormalizedPath
  else
    ExistingInstallCandidates := ExistingInstallCandidates + #13#10 + NormalizedPath;

  ExistingInstallCount := ExistingInstallCount + 1;
  if ExistingInstallPath = '' then
    ExistingInstallPath := NormalizedPath;

  Log('DeskCue install candidate detected from ' + Source + ': ' + NormalizedPath);
end;

procedure AddHeuristicInstallCandidate(Path: string; Source: string; RequireExecutable: Boolean);
var
  NormalizedPath: string;
begin
  NormalizedPath := NormalizeDirPath(Path);
  if NormalizedPath = '' then
    Exit;

  if IsExcludedHeuristicInstallPath(NormalizedPath) then
  begin
    Log('DeskCue ignored excluded heuristic install candidate from ' + Source + ': ' + NormalizedPath);
    Exit;
  end;

  AddInstallCandidate(NormalizedPath, Source, RequireExecutable);
end;

procedure AddRegistryInstallCandidate(RootKey: Integer; KeyName: string; Source: string);
var
  InstallPath: string;
begin
  InstallPath := '';
  if RegQueryStringValue(RootKey, KeyName, 'InstallLocation', InstallPath) then
    AddInstallCandidate(InstallPath, Source, False);
end;

procedure AddStartupRunInstallCandidate(RootKey: Integer; KeyName: string; Source: string);
var
  CommandValue: string;
  ExecutablePath: string;
begin
  CommandValue := '';
  if not RegQueryStringValue(RootKey, KeyName, 'DeskCue', CommandValue) then
    Exit;

  ExecutablePath := ExtractExecutablePath(CommandValue);
  if (ExecutablePath = '') or
     (CompareText(ExtractFileName(ExecutablePath), DeskCueLegacyExeName) <> 0) then
    Exit;

  AddHeuristicInstallCandidate(ExtractFileDir(ExecutablePath), Source, True);
end;

function IsLoadedUserAccountSid(SubkeyName: string): Boolean;
var
  UpperName: string;
  ClassesSuffix: string;
begin
  Result := False;
  UpperName := Uppercase(Trim(SubkeyName));
  if (UpperName = '') or
     (UpperName = '.DEFAULT') or
     (UpperName = 'S-1-5-18') or
     (UpperName = 'S-1-5-19') or
     (UpperName = 'S-1-5-20') then
    Exit;

  if Pos('S-1-', UpperName) <> 1 then
    Exit;

  ClassesSuffix := '_CLASSES';
  if (Length(UpperName) > Length(ClassesSuffix)) and
     (Copy(UpperName, Length(UpperName) - Length(ClassesSuffix) + 1, Length(ClassesSuffix)) = ClassesSuffix) then
    Exit;

  Result := True;
end;

function RegistryKeyMatchesInstallPath(
  RootKey: Integer;
  KeyName: string;
  CandidatePath: string): Boolean;
var
  RegisteredPath: string;
begin
  Result := False;
  RegisteredPath := '';
  if RegQueryStringValue(RootKey, KeyName, 'InstallLocation', RegisteredPath) then
    Result := SameInstallPath(RegisteredPath, CandidatePath);
end;

function HasMachineRegistrationForPath(CandidatePath: string): Boolean;
begin
  Result :=
    RegistryKeyMatchesInstallPath(HKEY_LOCAL_MACHINE, DeskCueInstallStateKey, CandidatePath) or
    RegistryKeyMatchesInstallPath(HKEY_LOCAL_MACHINE, DeskCueUninstallKey, CandidatePath) or
    RegistryKeyMatchesInstallPath(HKEY_LOCAL_MACHINE, DeskCueWowUninstallKey, CandidatePath);
end;

function HasCurrentUserRegistrationForPath(CandidatePath: string): Boolean;
begin
  Result :=
    RegistryKeyMatchesInstallPath(HKEY_CURRENT_USER, DeskCueInstallStateKey, CandidatePath) or
    RegistryKeyMatchesInstallPath(HKEY_CURRENT_USER, DeskCueUninstallKey, CandidatePath) or
    RegistryKeyMatchesInstallPath(HKEY_CURRENT_USER, DeskCueWowUninstallKey, CandidatePath);
end;

function HasLoadedUserHiveRegistrationForPath(CandidatePath: string): Boolean;
var
  UserSids: TArrayOfString;
  Index: Integer;
  Sid: string;
begin
  Result := False;
  if not RegGetSubkeyNames(HKEY_USERS, '', UserSids) then
    Exit;

  for Index := 0 to GetArrayLength(UserSids) - 1 do
  begin
    Sid := UserSids[Index];
    if IsLoadedUserAccountSid(Sid) then
    begin
      if RegistryKeyMatchesInstallPath(HKEY_USERS, Sid + '\' + DeskCueInstallStateKey, CandidatePath) or
         RegistryKeyMatchesInstallPath(HKEY_USERS, Sid + '\' + DeskCueUninstallKey, CandidatePath) or
         RegistryKeyMatchesInstallPath(HKEY_USERS, Sid + '\' + DeskCueWowUninstallKey, CandidatePath) then
      begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function TryReadShortcutTarget(ShortcutPath: string; var TargetPath: string): Boolean;
var
  ShellObject: Variant;
  ShortcutObject: Variant;
begin
  Result := False;
  TargetPath := '';
  if not FileExists(ShortcutPath) then
    Exit;

  try
    ShellObject := CreateOleObject('WScript.Shell');
    ShortcutObject := ShellObject.CreateShortcut(ShortcutPath);
    TargetPath := Trim(Format('%s', [ShortcutObject.TargetPath]));
    Result := TargetPath <> '';
  except
    Log('DeskCue could not inspect shortcut: ' + ShortcutPath);
  end;
end;

function ShortcutTargetsInstall(ShortcutPath: string; InstallPath: string): Boolean;
var
  TargetPath: string;
begin
  Result :=
    TryReadShortcutTarget(ShortcutPath, TargetPath) and
    SameInstallPath(ExtractFileDir(TargetPath), InstallPath) and
    (CompareText(ExtractFileName(TargetPath), DeskCueLegacyExeName) = 0);
end;

procedure AddShortcutInstallCandidate(ShortcutPath: string);
var
  TargetPath: string;
  TargetDirectory: string;
begin
  if not TryReadShortcutTarget(ShortcutPath, TargetPath) then
    Exit;

  if CompareText(ExtractFileName(TargetPath), DeskCueLegacyExeName) <> 0 then
    Exit;

  TargetDirectory := ExtractFileDir(TargetPath);
  AddInstallCandidate(TargetDirectory, 'shortcut ' + ShortcutPath, True);
end;

procedure AddHeuristicShortcutInstallCandidate(ShortcutPath: string);
var
  TargetPath: string;
begin
  if not TryReadShortcutTarget(ShortcutPath, TargetPath) then
    Exit;

  if CompareText(ExtractFileName(TargetPath), DeskCueLegacyExeName) <> 0 then
    Exit;

  AddHeuristicInstallCandidate(ExtractFileDir(TargetPath), 'profile shortcut ' + ShortcutPath, True);
end;

procedure AddLoadedUserHivesCandidates;
var
  UserSids: TArrayOfString;
  Index: Integer;
  Sid: string;
begin
  if not IsAdminInstallMode then
    Exit;

  if not RegGetSubkeyNames(HKEY_USERS, '', UserSids) then
    Exit;

  for Index := 0 to GetArrayLength(UserSids) - 1 do
  begin
    Sid := UserSids[Index];
    if IsLoadedUserAccountSid(Sid) then
    begin
      AddRegistryInstallCandidate(HKEY_USERS, Sid + '\' + DeskCueUninstallKey, 'HKU ' + Sid + ' uninstall');
      AddRegistryInstallCandidate(HKEY_USERS, Sid + '\' + DeskCueWowUninstallKey, 'HKU ' + Sid + ' 32-bit uninstall');
      AddRegistryInstallCandidate(HKEY_USERS, Sid + '\' + DeskCueInstallStateKey, 'HKU ' + Sid + ' DeskCue install state');
      AddStartupRunInstallCandidate(HKEY_USERS, Sid + '\' + DeskCueInstallStartupRunKey, 'HKU ' + Sid + ' Run startup');
    end;
  end;
end;

function IsInstallStartupTaskName(TaskName: string): Boolean;
begin
  Result :=
    (CompareText(TaskName, DeskCueInstallStartupTaskPrefix) = 0) or
    (Pos(Uppercase(DeskCueInstallStartupTaskPrefix + '-'), Uppercase(TaskName)) = 1);
end;

procedure AddStartupScheduledTaskCandidates;
var
  ScheduleService: Variant;
  RootFolder: Variant;
  RegisteredTasks: Variant;
  RegisteredTask: Variant;
  TaskDefinition: Variant;
  Actions: Variant;
  Action: Variant;
  ActionPath: string;
  ExecutablePath: string;
  TaskName: string;
  TaskIndex: Integer;
  ActionIndex: Integer;
begin
  try
    ScheduleService := CreateOleObject('Schedule.Service');
    ScheduleService.Connect;
    RootFolder := ScheduleService.GetFolder('\');
    RegisteredTasks := RootFolder.GetTasks(1);

    for TaskIndex := 1 to RegisteredTasks.Count do
    begin
      try
        RegisteredTask := RegisteredTasks.Item(TaskIndex);
        TaskName := RegisteredTask.Name;
        if IsInstallStartupTaskName(TaskName) then
        begin
          TaskDefinition := RegisteredTask.Definition;
          Actions := TaskDefinition.Actions;
          for ActionIndex := 1 to Actions.Count do
          begin
            ActionPath := '';
            try
              Action := Actions.Item(ActionIndex);
              ActionPath := Action.Path;
            except
              ActionPath := '';
            end;

            ExecutablePath := UnquoteExecutablePath(ActionPath);
            if (ExecutablePath <> '') and
               (CompareText(ExtractFileName(ExecutablePath), DeskCueLegacyExeName) = 0) then
              AddHeuristicInstallCandidate(
                ExtractFileDir(ExecutablePath),
                'startup scheduled task ' + TaskName,
                True);
          end;
        end;
      except
        // Skip unreadable/other-user tasks without aborting discovery of remaining tasks.
      end;
    end;
  except
    Log('DeskCue startup scheduled tasks could not be inspected during install discovery.');
  end;
end;

procedure AddAllUserProfileInstallCandidates;
var
  UsersRoot: string;
  ProfileRoot: string;
  FindRec: TFindRec;
begin
  if not IsAdminInstallMode then
    Exit;

  UsersRoot := GetUsersRootPath;
  if (UsersRoot = '') or (not DirExists(UsersRoot)) then
    Exit;

  if FindFirst(AddBackslash(UsersRoot) + '*', FindRec) then
  begin
    try
      repeat
        if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
           (not IsSharedOrTemplateProfileDirName(FindRec.Name)) then
        begin
          ProfileRoot := AddBackslash(UsersRoot) + FindRec.Name;
          AddHeuristicInstallCandidate(
            ProfileRoot + '\AppData\Local\Programs\DeskCue',
            'user profile default path (' + FindRec.Name + ')',
            True);
          AddHeuristicInstallCandidate(
            ProfileRoot + '\AppData\Local\DeskCue',
            'user profile legacy path (' + FindRec.Name + ')',
            True);
          AddHeuristicShortcutInstallCandidate(ProfileRoot + '\Desktop\DeskCue.lnk');
          AddHeuristicShortcutInstallCandidate(
            ProfileRoot + '\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\DeskCue.lnk');
          AddHeuristicShortcutInstallCandidate(
            ProfileRoot + '\AppData\Roaming\Microsoft\Windows\Start Menu\Programs\Startup\DeskCue.lnk');
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function HasAnyInstallFootprintForPath(CandidatePath: string): Boolean;
var
  NormalizedPath: string;
begin
  NormalizedPath := NormalizeDirPath(CandidatePath);
  Result :=
    (NormalizedPath <> '') and
    (HasMachineRegistrationForPath(NormalizedPath) or
     HasCurrentUserRegistrationForPath(NormalizedPath) or
     HasLoadedUserHiveRegistrationForPath(NormalizedPath) or
     FileExists(AddBackslash(NormalizedPath) + 'unins000.dat') or
     FileExists(AddBackslash(NormalizedPath) + 'unins000.exe') or
     SameInstallPath(NormalizedPath, ExpandConstant('{commonpf}\DeskCue')) or
     SameInstallPath(NormalizedPath, ExpandConstant('{commonpf32}\DeskCue')) or
     SameInstallPath(NormalizedPath, ExpandConstant('{localappdata}\Programs\DeskCue')) or
     SameInstallPath(NormalizedPath, ExpandConstant('{localappdata}\DeskCue')));
end;

procedure AddRunningUnregisteredProcessPath(CandidatePath: string; Source: string);
var
  NormalizedPath: string;
  Count: Integer;
  Index: Integer;
begin
  NormalizedPath := NormalizeDirPath(CandidatePath);
  if NormalizedPath = '' then
    Exit;

  Count := GetArrayLength(RunningUnregisteredProcessPaths);
  for Index := 0 to Count - 1 do
  begin
    if SameInstallPath(RunningUnregisteredProcessPaths[Index], NormalizedPath) then
      Exit;
  end;

  SetArrayLength(RunningUnregisteredProcessPaths, Count + 1);
  RunningUnregisteredProcessPaths[Count] := NormalizedPath;
  Log('DeskCue unregistered running process queued for pre-install shutdown from ' + Source + ': ' + NormalizedPath);
end;

procedure AddRunningExecutableCandidate(RawExecutablePath: string; Source: string);
var
  ExecutablePath: string;
  CandidateDir: string;
begin
  ExecutablePath := UnquoteExecutablePath(RawExecutablePath);
  if (ExecutablePath = '') or
     (CompareText(ExtractFileName(ExecutablePath), DeskCueLegacyExeName) <> 0) then
    Exit;

  CandidateDir := NormalizeDirPath(ExtractFileDir(ExecutablePath));
  if IsExcludedHeuristicInstallPath(CandidateDir) then
  begin
    Log('DeskCue ignored excluded running process from ' + Source + ': ' + CandidateDir);
    Exit;
  end;

  if HasAnyInstallFootprintForPath(CandidateDir) then
    AddHeuristicInstallCandidate(CandidateDir, Source, True)
  else
    AddRunningUnregisteredProcessPath(CandidateDir, Source);
end;

function AddRunningProcessCandidatesViaWin32: Boolean;
var
  Pids: TDeskCuePidBuffer;
  BytesReturned: Cardinal;
  Count: Integer;
  Index: Integer;
  SelfPid: Cardinal;
  Pid: Cardinal;
  ExecutablePath: string;
begin
  Result := False;
  if IsUninstaller then
    Exit;

  BytesReturned := 0;
  if K32EnumProcesses(Pids, DeskCuePidBufferCapacity * 4, BytesReturned) = 0 then
    Exit;

  Result := True;
  SelfPid := GetCurrentProcessId;
  Count := Integer(BytesReturned div 4);
  if Count > DeskCuePidBufferCapacity then
    Count := DeskCuePidBufferCapacity;

  for Index := 0 to Count - 1 do
  begin
    Pid := Pids.Ids[Index];
    if (Pid = 0) or (Pid = SelfPid) then
      Continue;

    if TryQueryProcessExecutablePath(Pid, ExecutablePath) then
      AddRunningExecutableCandidate(ExecutablePath, 'running DeskCue.exe process (Win32)');
  end;
end;

procedure AddRunningProcessInstallCandidates;
var
  Locator: Variant;
  Service: Variant;
  Processes: Variant;
  ProcessItem: Variant;
  ExecutablePathValue: Variant;
  ExecutablePath: string;
  Count: Integer;
  Index: Integer;
  Win32Succeeded: Boolean;
begin
  Win32Succeeded := AddRunningProcessCandidatesViaWin32;
  if Win32Succeeded then
    Exit;

  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\cimv2');
    Processes := Service.ExecQuery('SELECT ExecutablePath FROM Win32_Process WHERE Name = ''DeskCue.exe''');
    Count := Processes.Count;
    for Index := 0 to Count - 1 do
    begin
      ProcessItem := Processes.ItemIndex(Index);
      ExecutablePathValue := ProcessItem.ExecutablePath;
      if (not VarIsNull(ExecutablePathValue)) and (not VarIsEmpty(ExecutablePathValue)) then
      begin
        ExecutablePath := ExecutablePathValue;
        AddRunningExecutableCandidate(ExecutablePath, 'running DeskCue.exe process');
      end;
    end;
  except
    Log('DeskCue WMI running-process fallback failed (' + GetExceptionMessage + ').');
  end;
end;

procedure CollectDirectInstallCandidates;
begin
  ExistingInstallPath := '';
  ExistingInstallCount := 0;
  ExistingInstallCandidates := '';
  SetArrayLength(RunningUnregisteredProcessPaths, 0);

  AddRegistryInstallCandidate(HKEY_CURRENT_USER, DeskCueUninstallKey, 'HKCU uninstall');
  AddRegistryInstallCandidate(HKEY_CURRENT_USER, DeskCueWowUninstallKey, 'HKCU 32-bit uninstall');
  AddRegistryInstallCandidate(HKEY_LOCAL_MACHINE, DeskCueUninstallKey, 'HKLM uninstall');
  AddRegistryInstallCandidate(HKEY_LOCAL_MACHINE, DeskCueWowUninstallKey, 'HKLM 32-bit uninstall');
  AddRegistryInstallCandidate(HKEY_CURRENT_USER, DeskCueInstallStateKey, 'HKCU DeskCue install state');
  AddRegistryInstallCandidate(HKEY_LOCAL_MACHINE, DeskCueInstallStateKey, 'HKLM DeskCue install state');

  AddInstallCandidate(ExpandConstant('{localappdata}\Programs\DeskCue'), 'current default path', True);
  AddInstallCandidate(ExpandConstant('{localappdata}\DeskCue'), 'legacy user path', True);
  AddInstallCandidate(ExpandConstant('{commonpf}\DeskCue'), 'default Program Files path', True);
  AddInstallCandidate(ExpandConstant('{commonpf32}\DeskCue'), 'default Program Files (x86) path', True);

  AddShortcutInstallCandidate(ExpandConstant('{userprograms}\DeskCue.lnk'));
  AddShortcutInstallCandidate(ExpandConstant('{commonprograms}\DeskCue.lnk'));
  AddShortcutInstallCandidate(ExpandConstant('{userdesktop}\DeskCue.lnk'));
  AddShortcutInstallCandidate(ExpandConstant('{commondesktop}\DeskCue.lnk'));
  AddShortcutInstallCandidate(ExpandConstant('{userstartup}\DeskCue.lnk'));
  AddShortcutInstallCandidate(ExpandConstant('{commonstartup}\DeskCue.lnk'));
  AddShortcutInstallCandidate(ExpandConstant('{userappdata}\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\DeskCue.lnk'));

  AddStartupRunInstallCandidate(HKEY_CURRENT_USER, DeskCueInstallStartupRunKey, 'HKCU Run startup');
  AddStartupRunInstallCandidate(HKEY_LOCAL_MACHINE, DeskCueInstallStartupRunKey, 'HKLM Run startup');
  AddStartupRunInstallCandidate(HKEY_LOCAL_MACHINE, DeskCueInstallWowStartupRunKey, 'HKLM 32-bit Run startup');
  AddLoadedUserHivesCandidates;
  AddStartupScheduledTaskCandidates;
  AddAllUserProfileInstallCandidates;
  AddRunningProcessInstallCandidates;
end;

function TryReadExplicitDirectory(var DirectoryPath: string): Boolean;
var
  Index: Integer;
  Parameter: string;
  Prefix: string;
begin
  Result := False;
  DirectoryPath := '';
  Prefix := '/DIR=';

  for Index := 1 to ParamCount do
  begin
    Parameter := ParamStr(Index);
    if CompareText(Copy(Parameter, 1, Length(Prefix)), Prefix) = 0 then
    begin
      DirectoryPath := Copy(Parameter, Length(Prefix) + 1, MaxInt);
      if (Length(DirectoryPath) >= 2) and
         (Copy(DirectoryPath, 1, 1) = '"') and
         (Copy(DirectoryPath, Length(DirectoryPath), 1) = '"') then
        DirectoryPath := Copy(DirectoryPath, 2, Length(DirectoryPath) - 2);

      DirectoryPath := Trim(DirectoryPath);
      Result := DirectoryPath <> '';
      Exit;
    end;
  end;
end;

function GetDefaultInstallDir(Param: string): string;
begin
  if DirectInstallUpgrade and (ExistingInstallPath <> '') then
    Result := ExistingInstallPath
  else
    Result := ExpandConstant('{autopf}\DeskCue');
end;

function GetInstallScopeName(Param: string): string;
begin
  if IsAdminInstallMode then
    Result := 'all-users'
  else
    Result := 'current-user';
end;

function BuildInstallCandidateList: string;
begin
  Result := ExistingInstallCandidates;
  StringChangeEx(Result, #13#10, #13#10 + '  ', True);
  if Result <> '' then
    Result := '  ' + Result;
end;

function ShouldSuppressDirectInstallMessages: Boolean;
var
  Index: Integer;
  Parameter: string;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    Parameter := Uppercase(ParamStr(Index));
    if (Parameter = '/VERYSILENT') or (Parameter = '/SUPPRESSMSGBOXES') then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function HasInstallerCmdArg(ArgName: string): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    if CompareText(ParamStr(Index), ArgName) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function IsSilentInstallerRun: Boolean;
begin
  Result :=
    ShouldSuppressDirectInstallMessages or
    HasInstallerCmdArg('/SILENT');
end;

function CanSetWidgetPackageDefault: Boolean;
begin
  Result :=
    not RegValueExists(HKEY_CURRENT_USER, DeskCueSharedWidgetExtension, '') and
    not RegValueExists(HKEY_LOCAL_MACHINE, DeskCueSharedWidgetExtension, '') and
    not RegKeyExists(HKEY_CURRENT_USER,
      'Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.dbxwidget\UserChoice');
end;

// A pre-1.6.3.7 uninstaller may remove the entire shared extension. If other
// registrations are present, update in place first to replace that old log.
function LegacyMigrationWouldRemoveOtherHandlers(InstallPath: string): Boolean;
var
  Names: TArrayOfString;
  Mode, Value: string;
  I: Integer;
begin
  Result := False;
  if not RegKeyExists(HKEY_CURRENT_USER, DeskCueSharedWidgetExtension) then Exit;
  if RegistryKeyMatchesInstallPath(HKEY_CURRENT_USER, DeskCueInstallStateKey, InstallPath) and
     RegQueryStringValue(HKEY_CURRENT_USER, DeskCueInstallStateKey, 'WidgetAssociationMode', Mode) and
     (Mode = 'OpenWith-v1') then Exit;
  Result := True;
  if not RegGetSubkeyNames(HKEY_CURRENT_USER, DeskCueSharedWidgetExtension, Names) then Exit;
  if GetArrayLength(Names) > 0 then Exit;
  if not RegGetValueNames(HKEY_CURRENT_USER, DeskCueSharedWidgetExtension, Names) then Exit;
  for I := 0 to GetArrayLength(Names) - 1 do
    if (Names[I] <> '') or
       not RegQueryStringValue(HKEY_CURRENT_USER, DeskCueSharedWidgetExtension, '', Value) or
       (CompareText(Value, DeskCueWidgetProgId) <> 0) then Exit;
  Result := False;
end;

function CanMigrateCurrentUserInstallPath(CandidatePath: string): Boolean;
begin
  Result :=
    (NormalizeDirPath(CandidatePath) <> '') and
    (not HasMachineRegistrationForPath(CandidatePath)) and
    (HasCurrentUserRegistrationForPath(CandidatePath) or
     (IsPerUserProfileInstallPath(CandidatePath) and
      (not IsOtherUserProfileInstallPath(CandidatePath))));
end;

function IsPerUserMigrationTargetCompatible(ExplicitDirectory: string; CandidatePath: string): Boolean;
begin
  if Trim(ExplicitDirectory) = '' then
  begin
    Result := True;
    Exit;
  end;

  Result :=
    (not SameInstallPath(ExplicitDirectory, CandidatePath)) and
    (not IsPerUserProfileInstallPath(ExplicitDirectory));
end;

function BuildPerUserMigrateAllUsersParams: string;
begin
  Result := '/ALLUSERS /MIGRATEPERUSER /LANG=' + ActiveLanguage;
end;

function ResolvePerUserUninstallerPath(InstallPath: string; var UninstallerPath: string): Boolean;
var
  UninstallCommand: string;
  CandidatePath: string;
begin
  Result := False;
  UninstallerPath := '';
  InstallPath := NormalizeDirPath(InstallPath);
  if InstallPath = '' then
    Exit;

  if RegQueryStringValue(HKEY_CURRENT_USER, DeskCueUninstallKey, 'UninstallString', UninstallCommand) then
  begin
    CandidatePath := UnquoteExecutablePath(UninstallCommand);
    if (CandidatePath <> '') and
       SameInstallPath(ExtractFileDir(CandidatePath), InstallPath) and
       FileExists(CandidatePath) then
    begin
      UninstallerPath := CandidatePath;
      Result := True;
      Exit;
    end;
  end;

  if RegQueryStringValue(HKEY_CURRENT_USER, DeskCueWowUninstallKey, 'UninstallString', UninstallCommand) then
  begin
    CandidatePath := UnquoteExecutablePath(UninstallCommand);
    if (CandidatePath <> '') and
       SameInstallPath(ExtractFileDir(CandidatePath), InstallPath) and
       FileExists(CandidatePath) then
    begin
      UninstallerPath := CandidatePath;
      Result := True;
      Exit;
    end;
  end;

  CandidatePath := AddBackslash(InstallPath) + 'unins000.exe';
  if FileExists(CandidatePath) then
  begin
    UninstallerPath := CandidatePath;
    Result := True;
  end;
end;

function StartupCommandTargetsInstallPath(CommandValue: string; InstallPath: string): Boolean;
var
  ExecutablePath: string;
begin
  ExecutablePath := ExtractExecutablePath(CommandValue);
  Result :=
    (ExecutablePath <> '') and
    (CompareText(ExtractFileName(ExecutablePath), DeskCueLegacyExeName) = 0) and
    SameInstallPath(ExtractFileDir(ExecutablePath), InstallPath);
end;

function StartupApprovalDisabled(KeyName, ValueName: string): Boolean;
var
  Approval: AnsiString;
begin
  Result := False;
  if not RegValueExists(HKEY_CURRENT_USER, KeyName, ValueName) then Exit;
  // A present but unreadable approval must not turn into an opt-in.
  Result := True;
  if RegQueryBinaryValue(HKEY_CURRENT_USER, KeyName, ValueName, Approval) then
    Result := (Length(Approval) > 0) and ((Ord(Approval[1]) and 1) <> 0);
end;

function StartupAccountMatches(UserId: string): Boolean;
var
  ProfilePath: string;
begin
  Result := (CompareText(UserId, GetUserNameString) = 0) or
    (CompareText(UserId, GetEnv('USERDOMAIN') + '\' + GetUserNameString) = 0);
  if (not Result) and IsLoadedUserAccountSid(UserId) then
    if RegQueryStringValue(HKEY_LOCAL_MACHINE,
         'Software\Microsoft\Windows NT\CurrentVersion\ProfileList\' + UserId,
         'ProfileImagePath', ProfilePath) then
      Result := SameInstallPath(ProfilePath, GetEnv('USERPROFILE'));
end;

function DetectPerUserAutoStartForPath(InstallPath: string): Boolean;
var
  CommandValue: string;
  TaskEnabled: Boolean;
  Triggers, Trigger: Variant;
  ScheduleService: Variant;
  RootFolder: Variant;
  RegisteredTasks: Variant;
  RegisteredTask: Variant;
  TaskDefinition: Variant;
  Actions: Variant;
  Action: Variant;
  ActionPath: string;
  ExecutablePath: string;
  TaskName: string;
  TaskIndex: Integer;
  ActionIndex: Integer;
begin
  Result := False;
  PendingPerUserMigrationOptOut := False;
  InstallPath := NormalizeDirPath(InstallPath);
  if (InstallPath = '') or IsOtherUserProfileInstallPath(InstallPath) then Exit;

  if RegQueryStringValue(HKEY_CURRENT_USER, DeskCueInstallStartupRunKey, 'DeskCue', CommandValue) and
     StartupCommandTargetsInstallPath(CommandValue, InstallPath) then
  begin
    PendingPerUserMigrationOptOut := StartupApprovalDisabled(
      'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run', 'DeskCue');
    if PendingPerUserMigrationOptOut then Exit;
    Result := True;
  end;

  if ShortcutTargetsInstall(ExpandConstant('{userstartup}\DeskCue.lnk'), InstallPath) then
  begin
    PendingPerUserMigrationOptOut := StartupApprovalDisabled(
      'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder', 'DeskCue.lnk');
    if PendingPerUserMigrationOptOut then
    begin
      Result := False;
      Exit;
    end;
    Result := True;
  end;

  try
    ScheduleService := CreateOleObject('Schedule.Service');
    ScheduleService.Connect;
    RootFolder := ScheduleService.GetFolder('\');
    RegisteredTasks := RootFolder.GetTasks(1);
    for TaskIndex := 1 to RegisteredTasks.Count do
    begin
      try
        RegisteredTask := RegisteredTasks.Item(TaskIndex);
        TaskName := RegisteredTask.Name;
        if IsInstallStartupTaskName(TaskName) then
        begin
          TaskDefinition := RegisteredTask.Definition;
          if not StartupAccountMatches(TaskDefinition.Principal.UserId) then Continue;
          Actions := TaskDefinition.Actions;
          for ActionIndex := 1 to Actions.Count do
          begin
            ActionPath := '';
            try
              Action := Actions.Item(ActionIndex);
              ActionPath := Action.Path;
            except
              ActionPath := '';
            end;

            ExecutablePath := UnquoteExecutablePath(ActionPath);
            if (ExecutablePath <> '') and
               (CompareText(ExtractFileName(ExecutablePath), DeskCueLegacyExeName) = 0) and
               SameInstallPath(ExtractFileDir(ExecutablePath), InstallPath) then
            begin
              // Disabled tasks and logon triggers veto any other active entry.
              TaskEnabled := RegisteredTask.Enabled;
              Triggers := TaskDefinition.Triggers;
              if TaskEnabled and (Triggers.Count = 1) then
              begin
                Trigger := Triggers.Item(1);
                TaskEnabled := Trigger.Enabled;
              end;
              if not TaskEnabled then
              begin
                PendingPerUserMigrationOptOut := True;
                Result := False;
                Exit;
              end;
              Result := True;
            end;
          end;
        end;
      except
      end;
    end;
  except
  end;
end;

procedure ClearOwnerCheckedCurrentUserRegistry(InstallPath: string);
var
  CommandValue: string;
begin
  InstallPath := NormalizeDirPath(InstallPath);
  if InstallPath = '' then
    Exit;

  if RegistryKeyMatchesInstallPath(HKEY_CURRENT_USER, DeskCueUninstallKey, InstallPath) then
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, DeskCueUninstallKey);
  if RegistryKeyMatchesInstallPath(HKEY_CURRENT_USER, DeskCueWowUninstallKey, InstallPath) then
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, DeskCueWowUninstallKey);
  if RegistryKeyMatchesInstallPath(HKEY_CURRENT_USER, DeskCueInstallStateKey, InstallPath) then
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, DeskCueInstallStateKey);

  if RegQueryStringValue(HKEY_CURRENT_USER, DeskCueInstallStartupRunKey, 'DeskCue', CommandValue) and
     StartupCommandTargetsInstallPath(CommandValue, InstallPath) then
    RegDeleteValue(HKEY_CURRENT_USER, DeskCueInstallStartupRunKey, 'DeskCue');
end;

procedure RemoveOwnerCheckedPerUserShortcuts(InstallPath: string);
var
  ShortcutPath: string;
begin
  InstallPath := NormalizeDirPath(InstallPath);
  if InstallPath = '' then
    Exit;

  ShortcutPath := ExpandConstant('{userdesktop}\DeskCue.lnk');
  if ShortcutTargetsInstall(ShortcutPath, InstallPath) then
    DeleteFile(ShortcutPath);

  ShortcutPath := ExpandConstant('{userprograms}\DeskCue.lnk');
  if ShortcutTargetsInstall(ShortcutPath, InstallPath) then
    DeleteFile(ShortcutPath);

  ShortcutPath := ExpandConstant('{userstartup}\DeskCue.lnk');
  if ShortcutTargetsInstall(ShortcutPath, InstallPath) then
    DeleteFile(ShortcutPath);
end;

function MigrateOutOldPerUserInstallation(InstallPath: string; var ErrorText: string): Boolean;
var
  UninstallerPath: string;
  OldExePath: string;
  ResultCode: Integer;
  PollAttempt: Integer;
begin
  Result := False;
  ErrorText := '';
  InstallPath := NormalizeDirPath(InstallPath);
  if InstallPath = '' then
  begin
    Result := True;
    Exit;
  end;

  OldExePath := AddBackslash(InstallPath) + DeskCueLegacyExeName;
  if ResolvePerUserUninstallerPath(InstallPath, UninstallerPath) then
  begin
    if LegacyMigrationWouldRemoveOtherHandlers(InstallPath) then
    begin
      ErrorText := ExpandConstant('{cm:PerUserUpdateFirst}');
      Exit;
    end;
    Log('DeskCue migrating out per-user installation using uninstaller: ' + UninstallerPath);
    ResultCode := 0;
    if Exec(UninstallerPath, '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', InstallPath, SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    begin
      Log('DeskCue per-user uninstaller phase 1 completed with exitCode=' + IntToStr(ResultCode) + '.');
      // Inno Setup uninstallers hand off final file/registry cleanup to a
      // temporary second-phase helper process before self-deleting. Wait up
      // to 15 seconds for the old executable and uninstaller to finish vanishing.
      for PollAttempt := 1 to 75 do
      begin
        if (not FileExists(UninstallerPath)) and
           (not FileExists(OldExePath)) and
           (not HasCurrentUserRegistrationForPath(InstallPath)) then
          Break;
        Sleep(200);
      end;
    end
    else
      Log('DeskCue per-user uninstaller launch failed with errorCode=' + IntToStr(ResultCode) + '.');
  end;

  ClearOwnerCheckedCurrentUserRegistry(InstallPath);
  RemoveOwnerCheckedPerUserShortcuts(InstallPath);

  // If the legacy directory had no unins000.exe (or phase 2 left DeskCue.exe
  // behind), remove the executable binary so future upgrades never see two
  // Side-by-Side DeskCue.exe copies, and remove the directory only if empty.
  if FileExists(OldExePath) then
    DeleteFile(OldExePath);
  RemoveDir(InstallPath);

  if FileExists(OldExePath) or HasCurrentUserRegistrationForPath(InstallPath) then
  begin
    ErrorText := FmtMessage(ExpandConstant('{cm:PerUserMigrateCleanupFailed}'), [InstallPath]);
    Log('DeskCue per-user migration failed: previous installation still present at ' + InstallPath);
    Exit;
  end;

  Log('DeskCue per-user migration cleanup succeeded for: ' + InstallPath);
  Result := True;
end;

procedure RestoreMigratedStartupFromState(TargetDir, StateKey, RunKey: string; AllUsers: Boolean);
var
  ExePath, PendingDir, ExistingRun: string;
begin
  if InstalledProxyCheckFailed or not AllUsers or PendingPerUserMigrationOptOut then Exit;
  if not PendingPerUserMigrationAutoStart then
    if not RegQueryStringValue(HKEY_CURRENT_USER, StateKey, 'PendingStartupRepairDir', PendingDir)
       or not SameInstallPath(PendingDir, TargetDir) then Exit;
  if (PendingPerUserMigrationSourcePath <> '') and
     IsOtherUserProfileInstallPath(PendingPerUserMigrationSourcePath) then
    Exit;

  TargetDir := NormalizeDirPath(TargetDir);
  ExePath := AddBackslash(TargetDir) + DeskCueLegacyExeName;
  if not FileExists(ExePath) then
    Exit;

  // A repair can be much later. Never overwrite a new owner's startup command.
  if RegValueExists(HKEY_CURRENT_USER, RunKey, 'DeskCue') then
    if (not RegQueryStringValue(HKEY_CURRENT_USER, RunKey, 'DeskCue', ExistingRun)) or
       (not StartupCommandTargetsInstallPath(ExistingRun, TargetDir)) then
    begin
      Log('DeskCue preserved a different startup target during migration repair.');
      Exit;
    end;

  if RegWriteStringValue(
       HKEY_CURRENT_USER,
       RunKey,
       'DeskCue',
       '"' + ExePath + '" --startup') then
  begin
    RegDeleteValue(HKEY_CURRENT_USER, StateKey, 'PendingStartupRepairDir');
    Log('DeskCue restored autostart Run entry after per-user migration: ' + ExePath);
  end
  else
    Log('DeskCue could not write autostart Run entry after per-user migration.');
end;

procedure RestoreMigratedPerUserAutoStart(TargetDir: string);
begin
  RestoreMigratedStartupFromState(TargetDir, DeskCueInstallStateKey, DeskCueInstallStartupRunKey, IsAdminInstallMode);
end;

const
  // PE machine field (IMAGE_FILE_HEADER.Machine) of an ARM64 image. The
  // guard below only blocks this one direction: the x64 installer is the
  // default download everywhere, so it is the one that lands on ARM64
  // machines by accident; the deliberate x64 -> ARM64 conversion stays open.
  DESKCUE_PE_MACHINE_ARM64 = $AA64;

function ExpectedInstallerPeMachine: Integer;
begin
  Result := {#DeskCueInstallerPeMachineHex};
end;

// Read the binary PE fields into preallocated byte strings. A zero-length
// buffer cannot receive a TStream.Read, even for a healthy executable.
function TryReadPeMachine(FileName: string; var Machine: Integer): Boolean;
var
  Stream: TFileStream;
  S: AnsiString;
  PeOffset: Integer;
begin
  Result := False;
  Machine := 0;
  if not FileExists(FileName) then
    Exit;
  try
    Stream := TFileStream.Create(FileName, fmOpenRead or fmShareDenyNone);
    try
      if Stream.Size < $40 then
        Exit;
      Stream.Seek($3C, soFromBeginning);
      SetLength(S, 4);
      if Stream.Read(S, 4) <> 4 then
        Exit;
      PeOffset := Ord(S[1]) or (Ord(S[2]) shl 8) or (Ord(S[3]) shl 16) or
        (Ord(S[4]) shl 24);
      if (PeOffset < 0) or (PeOffset + 6 > Stream.Size) then
        Exit;
      Stream.Seek(PeOffset, soFromBeginning);
      SetLength(S, 6);
      if Stream.Read(S, 6) <> 6 then
        Exit;
      if (S[1] <> 'P') or (S[2] <> 'E') or (S[3] <> #0) or (S[4] <> #0) then
        Exit;
      Machine := Ord(S[5]) or (Ord(S[6]) shl 8);
      Result := True;
    finally
      Stream.Free;
    end;
  except
    Result := False;
    Machine := 0;
  end;
end;

#include "DeskCue.ProxySelfTest.iss"

procedure VerifyInstalledThumbnailProxy;
var
  ProxyPath, Failure: string;
  Machine: Integer;
begin
  InstalledProxyCheckFailed := True;
  ProxyPath := ExpandConstant('{app}\DeskCue.ThumbnailProxy.exe');
  if not TryReadPeMachine(ProxyPath, Machine) or (Machine <> ExpectedInstallerPeMachine) then
    Failure := 'Missing or incompatible thumbnail proxy'
  else
    Failure := RunDeskCueProxySelfTest(ProxyPath, 15000);
  if Failure <> '' then
  begin
    Log('Post-install verification failed: ' + Failure + '. Repair by rerunning Setup in the same directory: ' + WizardDirValue);
    InstalledProxyFailure := Failure + '. ' + ExpandConstant('{cm:ProxyRepairHint}');
    if not WizardSilent then SuppressibleMsgBox(InstalledProxyFailure, mbError, MB_OK, IDOK);
    Exit;
  end;
  InstalledProxyCheckFailed := False;
end;

function CanLaunchVerifiedDeskCue: Boolean;
begin
  Result := not InstalledProxyCheckFailed;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if (CurPageID = wpFinished) and InstalledProxyCheckFailed then
  begin
    WizardForm.FinishedHeadingLabel.Caption := SetupMessage(msgErrorTitle);
    WizardForm.FinishedLabel.Caption := InstalledProxyFailure;
  end;
end;

function GetCustomSetupExitCode: Integer;
begin
  if InstalledProxyCheckFailed then Result := 12 else Result := 0;
end;

function HasStoreDeskCueUnderRegistryRoot(RootKey: Integer; SubKeyPath: string; SourceLabel: string): Boolean;
var
  SubkeyNames: TArrayOfString;
  Index: Integer;
  PackageName: string;
begin
  Result := False;
  if not RegGetSubkeyNames(RootKey, SubKeyPath, SubkeyNames) then
    Exit;

  for Index := 0 to GetArrayLength(SubkeyNames) - 1 do
  begin
    PackageName := SubkeyNames[Index];
    if (CompareText(PackageName, 'CyberShadowX.DeskCue') = 0) or
       (CompareText(Copy(PackageName, 1, Length('CyberShadowX.DeskCue_')), 'CyberShadowX.DeskCue_') = 0) then
    begin
      Result := True;
      Log('DeskCue setup detected existing Microsoft Store edition (' + SourceLabel + '): ' + PackageName);
      Exit;
    end;
  end;
end;

function IsStoreDeskCueInstalledForSetup: Boolean;
var
  UserSids: TArrayOfString;
  Index: Integer;
  Sid: string;
begin
  Result := HasStoreDeskCueUnderRegistryRoot(
    HKEY_CURRENT_USER,
    'Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages',
    'HKCU');
  if Result or (not IsAdminInstallMode) then
    Exit;

  // Under Over-the-Shoulder UAC elevation (standard user elevating with a
  // separate admin account), HKCU belongs to the admin; scan loaded user hives
  // so the standard user's Store DeskCue installation is still detected.
  if not RegGetSubkeyNames(HKEY_USERS, '', UserSids) then
    Exit;

  for Index := 0 to GetArrayLength(UserSids) - 1 do
  begin
    Sid := UserSids[Index];
    if IsLoadedUserAccountSid(Sid) and
       HasStoreDeskCueUnderRegistryRoot(
         HKEY_USERS,
         Sid + '\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages',
         'HKU\' + Sid) then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

#include "DeskCue.Update.iss"

function PrepareDirectInstallPlan: Boolean;
var
  ExplicitDirectory: string;
  MessageText: string;
  ExistingMachine: Integer;
  MigrationApproved: Boolean;
  MigrationChoice: Integer;
  MigrationButtons: TArrayOfString;
  RelaunchErrorCode: Integer;
begin
  Result := False;
  DirectInstallUpgrade := False;
  AutomaticUpdate := False;
  PendingPerUserMigrationSourcePath := '';
  PendingPerUserMigrationAutoStart := False;
  CollectDirectInstallCandidates;

  ExplicitDirectory := '';
  if TryReadExplicitDirectory(ExplicitDirectory) and IsDeskCueInstallPath(ExplicitDirectory) then
    AddInstallCandidate(ExplicitDirectory, 'explicit /DIR path', True);

  // x64 Setup can start on ARM64 to guide old clients that picked the
  // primary feed URL. Block an incompatible payload before ANY install.
  if (ExpectedInstallerPeMachine <> DESKCUE_PE_MACHINE_ARM64) and (not IsX64Compatible) then
  begin
    Log('DeskCue update rejected: system cannot run x64.');
    ExplainUpdateRejection(ExplicitDirectory, True);
    Exit;
  end;

  if IsDeskCueUpdateRun then
  begin
    Result := PrepareAutomaticUpdate(ExplicitDirectory);
    if not Result then
      ExplainUpdateRejection(ExplicitDirectory, False);
    Exit;
  end;

  if ExistingInstallCount > 1 then
  begin
    MessageText :=
      ExpandConstant('{cm:MultipleInstallationsTitle}') + #13#10#13#10 +
      FmtMessage(ExpandConstant('{cm:MultipleInstallationsBody}'), [BuildInstallCandidateList]) + #13#10#13#10 +
      ExpandConstant('{cm:MultipleInstallationsFooter}');
    Log('DeskCue installation blocked because multiple installations were detected: ' + ExistingInstallCandidates);
    if not ShouldSuppressDirectInstallMessages then
      MsgBox(MessageText, mbError, MB_OK);
    Exit;
  end;

  if ExistingInstallCount = 1 then
  begin
    // Architecture guard: silently replacing a native ARM64 install with
    // the emulated x64 build strands every future update on the x64 channel
    // (the running x64 process always selects x64 assets). The deliberate
    // conversion direction — the ARM64 installer over an x64 install —
    // stays allowed.
    if (ExpectedInstallerPeMachine <> DESKCUE_PE_MACHINE_ARM64) and
       TryReadPeMachine(AddBackslash(ExistingInstallPath) + '{#MyAppExeName}', ExistingMachine) and
       (ExistingMachine = DESKCUE_PE_MACHINE_ARM64) then
    begin
      MessageText := FmtMessage(ExpandConstant('{cm:ArchitectureMismatchBody}'), [ExistingInstallPath]);
      Log('DeskCue installation blocked: the existing DeskCue.exe is the native ARM64 build; this installer is x64.');
      if not ShouldSuppressDirectInstallMessages then
        MsgBox(MessageText, mbError, MB_OK);
      DirectInstallUpgrade := False;
      Exit;
    end;

    if IsAdminInstallMode and
       (not HasMachineRegistrationForPath(ExistingInstallPath)) and
       (HasCurrentUserRegistrationForPath(ExistingInstallPath) or
        HasLoadedUserHiveRegistrationForPath(ExistingInstallPath) or
        IsPerUserProfileInstallPath(ExistingInstallPath)) then
    begin
      if CanMigrateCurrentUserInstallPath(ExistingInstallPath) and
         IsPerUserMigrationTargetCompatible(ExplicitDirectory, ExistingInstallPath) and
         (HasInstallerCmdArg('/MIGRATEPERUSER') or
          (not IsSilentInstallerRun) or
          HasInstallerCmdArg('/ALLUSERS')) then
      begin
        if LegacyMigrationWouldRemoveOtherHandlers(ExistingInstallPath) then
        begin
          MessageText := ExpandConstant('{cm:PerUserUpdateFirst}');
          if not ShouldSuppressDirectInstallMessages then
            MsgBox(MessageText, mbInformation, MB_OK);
          DirectInstallUpgrade := False;
          Exit;
        end;
        MigrationApproved :=
          HasInstallerCmdArg('/MIGRATEPERUSER') or
          ShouldSuppressDirectInstallMessages or
          (IsSilentInstallerRun and HasInstallerCmdArg('/ALLUSERS'));
        if not MigrationApproved then
        begin
          MessageText := FmtMessage(ExpandConstant('{cm:PerUserMigrateConfirmBody}'), [ExistingInstallPath]);
          MigrationApproved :=
            MsgBox(MessageText, mbConfirmation, MB_YESNO or MB_DEFBUTTON1) = IDYES;
        end;

        if not MigrationApproved then
        begin
          Log('DeskCue setup cancelled by user at per-user to all-users migration confirmation.');
          DirectInstallUpgrade := False;
          Exit;
        end;

        PendingPerUserMigrationSourcePath := ExistingInstallPath;
        DirectInstallUpgrade := False;
        Log('DeskCue will migrate per-user installation from "' + ExistingInstallPath + '" to all-users mode.');
        Result := True;
        Exit;
      end;

      MessageText := FmtMessage(ExpandConstant('{cm:PerUserUpgradeScopeMismatch}'), [ExistingInstallPath]);
      Log('DeskCue installation blocked: existing per-user installation cannot be upgraded in all-users mode: ' + ExistingInstallPath);
      if not ShouldSuppressDirectInstallMessages then
        MsgBox(MessageText, mbError, MB_OK);
      DirectInstallUpgrade := False;
      Exit;
    end;

    if (not IsAdminInstallMode) and
       HasMachineRegistrationForPath(ExistingInstallPath) then
    begin
      MessageText := FmtMessage(ExpandConstant('{cm:AllUsersUpgradeScopeMismatch}'), [ExistingInstallPath]);
      Log('DeskCue installation blocked: existing all-users installation cannot be upgraded in per-user mode: ' + ExistingInstallPath);
      if not ShouldSuppressDirectInstallMessages then
        MsgBox(MessageText, mbError, MB_OK);
      DirectInstallUpgrade := False;
      Exit;
    end;

    DirectInstallUpgrade := True;
    if (ExplicitDirectory <> '') and
       (not SameInstallPath(ExplicitDirectory, ExistingInstallPath)) then
    begin
      MessageText := FmtMessage(ExpandConstant('{cm:UpgradeDirectoryMismatch}'), [ExistingInstallPath, ExplicitDirectory]);
      Log('DeskCue installation blocked because /DIR does not match the existing install: ' + ExplicitDirectory);
      if not ShouldSuppressDirectInstallMessages then
        MsgBox(MessageText, mbError, MB_OK);
      DirectInstallUpgrade := False;
      Exit;
    end;

    // Interactive upgrade of a per-user install: because UsePreviousPrivileges=yes
    // locks normal double-clicks into per-user mode without showing the Inno scope
    // dialog, offer the option to change installation scope where safe.
    // A location change alone cannot enable UIAccess in unsigned builds.
    // Never trigger on DeskCue.Updater (/CURRENTUSER) or silent runs.
    if (not IsAdminInstallMode) and
       (not HasInstallerCmdArg('/CURRENTUSER')) and
       (not HasInstallerCmdArg('/MIGRATEPERUSER')) and
       (not IsSilentInstallerRun) and
       (ExplicitDirectory = '') and
       CanMigrateCurrentUserInstallPath(ExistingInstallPath) and
       not LegacyMigrationWouldRemoveOtherHandlers(ExistingInstallPath) then
    begin
      MigrationButtons := [
        ExpandConstant('{cm:PerUserMigrateToAllUsersButton}'),
        ExpandConstant('{cm:PerUserKeepInPlaceButton}')];
      MigrationChoice := SuppressibleTaskDialogMsgBox(
        ExpandConstant('{cm:PerUserMigrateTitle}'),
        FmtMessage(ExpandConstant('{cm:PerUserMigratePrompt}'), [ExistingInstallPath]),
        mbConfirmation,
        MB_YESNOCANCEL,
        MigrationButtons,
        0,
        IDNO);

      if MigrationChoice = IDCANCEL then
      begin
        Log('DeskCue setup cancelled by user at per-user migration prompt.');
        DirectInstallUpgrade := False;
        Exit;
      end;

      if MigrationChoice = IDYES then
      begin
        RelaunchErrorCode := 0;
        if ShellExec(
             'runas',
             ExpandConstant('{srcexe}'),
             BuildPerUserMigrateAllUsersParams,
             '',
             SW_SHOWNORMAL,
             ewNoWait,
             RelaunchErrorCode) then
        begin
          Log('DeskCue launched elevated all-users setup to migrate per-user installation: ' + ExistingInstallPath);
          DirectInstallUpgrade := False;
          Exit;
        end;

        Log('DeskCue elevated migration relaunch declined or failed (errorCode=' + IntToStr(RelaunchErrorCode) + ').');
        MsgBox(ExpandConstant('{cm:PerUserMigrateElevationCancelled}'), mbInformation, MB_OK);
        DirectInstallUpgrade := False;
        Exit;
      end;

      Log('User chose in-place per-user upgrade at: ' + ExistingInstallPath);
    end;

    Log('DeskCue upgrade locked to existing install directory: ' + ExistingInstallPath);
  end
  else
  begin
    Log('DeskCue installation plan: first install.');
    if IsStoreDeskCueInstalledForSetup and (not ShouldSuppressDirectInstallMessages) then
    begin
      if MsgBox(ExpandConstant('{cm:StoreEditionInstallNotice}'), mbConfirmation, MB_YESNO) <> IDYES then
      begin
        Log('DeskCue installation cancelled by user because Microsoft Store edition is already installed.');
        Exit;
      end;
      Log('User chose to continue Direct installation alongside an existing Microsoft Store edition.');
    end;
  end;

  Result := True;
end;

function OpenDeskCueImage(Path: string; Access, Share: Cardinal; Security: THandle;
  Disposition, Flags: Cardinal; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';

// OPEN_EXISTING never creates or truncates the file. A running image denies
// write access even when the process cannot be enumerated or queried.
function TryReserveDeskCueImage(Path: string; var Image: THandle): Boolean;
var
  ErrorCode: Integer;
begin
  // GENERIC_WRITE | DELETE, share read/write/delete, OPEN_EXISTING.
  Image := OpenDeskCueImage(Path, $40010000, 7, 0, 3, 0, 0);
  Result := Image <> THandle(-1);
  if Result then
    Exit;
  ErrorCode := DLLGetLastError;
  Image := 0;
  Result := (ErrorCode = 2) or (ErrorCode = 3);
  if not Result then
    Log(Format('DeskCue image unavailable: Win32=%d Path=%s', [ErrorCode, Path]));
end;

function StopDeskCueProcessesAtPath(InstallPath: string): Boolean;
var
  Pids: TDeskCuePidBuffer;
  BytesReturned: Cardinal;
  Count: Integer;
  Pass: Integer;
  Index: Integer;
  PollAttempt: Integer;
  SelfPid: Cardinal;
  Pid: Cardinal;
  ExecutablePath: string;
  ProcessHandle: THandle;
  HadFailure: Boolean;
  StoppedAnyInPass: Boolean;
begin
  Result := True;
  InstallPath := NormalizeDirPath(InstallPath);
  if InstallPath = '' then
    Exit;

  Log('DeskCue stopping processes under: ' + InstallPath);
  HadFailure := False;
  SelfPid := GetCurrentProcessId;

  // Run at most two passes so any child companion (such as ThumbnailProxy or
  // Studio/Settings host) spawned while the main process was terminating in
  // pass 1 is also caught cleanly before file replacement.
  for Pass := 1 to 2 do
  begin
    StoppedAnyInPass := False;
    BytesReturned := 0;
    if K32EnumProcesses(Pids, DeskCuePidBufferCapacity * 4, BytesReturned) = 0 then
    begin
      Log('DeskCue K32EnumProcesses failed during path-scoped process shutdown.');
      Result := False;
      Exit;
    end;

    Count := Integer(BytesReturned div 4);
    if Count > DeskCuePidBufferCapacity then
      Count := DeskCuePidBufferCapacity;

    for Index := 0 to Count - 1 do
    begin
      Pid := Pids.Ids[Index];
      if (Pid = 0) or (Pid = SelfPid) then
        Continue;

      if not TryQueryProcessExecutablePath(Pid, ExecutablePath) then
        Continue;

      if (not IsManagedDeskCueProcessName(ExtractFileName(ExecutablePath))) or
         (not SameInstallPath(ExtractFileDir(ExecutablePath), InstallPath)) then
        Continue;

      StoppedAnyInPass := True;
      ProcessHandle := OpenProcess(
        DeskCueProcessTerminateAccess or DeskCueProcessSynchronizeAccess,
        0,
        Pid);
      if ProcessHandle <> 0 then
      begin
        try
          if TerminateProcess(ProcessHandle, 0) <> 0 then
            WaitForSingleObject(ProcessHandle, DeskCueProcessWaitTimeoutMs);
        finally
          CloseHandle(ProcessHandle);
        end;
      end
      else
      begin
        ProcessHandle := OpenProcess(DeskCueProcessTerminateAccess, 0, Pid);
        if ProcessHandle <> 0 then
        begin
          try
            TerminateProcess(ProcessHandle, 0);
          finally
            CloseHandle(ProcessHandle);
          end;

          for PollAttempt := 1 to 50 do
          begin
            if not IsProcessStillActive(Pid) then
              Break;
            Sleep(100);
          end;
        end;
      end;

      if IsProcessStillActive(Pid) then
      begin
        HadFailure := True;
        Log('DeskCue process did not exit within timeout: PID=' + IntToStr(Integer(Pid)) + ' Path=' + ExecutablePath);
      end
      else
        Log('DeskCue stopped process: PID=' + IntToStr(Integer(Pid)) + ' Path=' + ExecutablePath);
    end;

    if (not StoppedAnyInPass) or HadFailure then
      Break;
  end;

  Result := not HadFailure;
end;
