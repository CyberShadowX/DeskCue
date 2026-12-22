[Code]
var
  ReservedDeskCueImage: THandle;
  InstalledImageVerified: Boolean;
  InstallingDeskCueImage: Boolean;

procedure ReleaseDeskCueImage;
begin
  if ReservedDeskCueImage <> 0 then
  begin
    CloseHandle(ReservedDeskCueImage);
    ReservedDeskCueImage := 0;
  end;
end;

// Diagnostic only. Never log the full command line or stop the AI client.
procedure LogDeskCueImageOwners(Path: string);
var
  Locator, Service, Processes, Item: Variant;
  Index: Integer;
  Args, Role: string;
begin
  try
    Locator := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Locator.ConnectServer('.', 'root\cimv2');
    Processes := Service.ExecQuery('SELECT ProcessId, ExecutablePath, CommandLine FROM Win32_Process WHERE Name = ''DeskCue.exe''');
    for Index := 0 to Processes.Count - 1 do
    begin
      Item := Processes.ItemIndex(Index);
      if VarIsNull(Item.ExecutablePath) then
        Continue;
      if CompareText(Item.ExecutablePath, Path) <> 0 then
        Continue;
      Role := 'main/other';
      if not VarIsNull(Item.CommandLine) then
      begin
        Args := Item.CommandLine;
        Args := Lowercase(Args);
        if Pos('--mcp', Args) > 0 then
          Role := 'MCP'
        else if Pos('--settings', Args) > 0 then
          Role := 'settings';
      end;
      Log('DeskCue image still running: PID=' + IntToStr(Item.ProcessId) + ' Role=' + Role);
    end;
  except
    Log('DeskCue image owner lookup unavailable.');
  end;
end;

function ReserveDeskCueImage(Directory: string): Boolean;
var
  Attempt: Integer;
  Path: string;
begin
  ReleaseDeskCueImage;
  Path := AddBackslash(Directory) + DeskCueLegacyExeName;
  for Attempt := 1 to 6 do
  begin
    Result := TryReserveDeskCueImage(Path, ReservedDeskCueImage);
    if Result then
      Exit;
    if Attempt < 6 then
      Sleep(200);
  end;
  LogDeskCueImageOwners(Path);
end;

#ifdef DeskCueHasShellExtension
#include "DeskCue.ShellExtensionGuard.iss"
#endif

// Restart Manager and dependency setup may give a client time to reconnect.
// Hold the write handle through extension staging until Inno replaces DeskCue.exe.
<event('CurStepChanged')>
procedure GuardDeskCueReplacement(CurStep: TSetupStep);
begin
#ifdef DeskCueHasShellExtension
  if CurStep = ssPostInstall then
  begin
    ShellInstallCommitted := True;
    CleanupRetiredShellExtensions(WizardDirValue);
  end;
#endif
  if CurStep <> ssInstall then
    Exit;
  InstallingDeskCueImage := True;
  while not ReserveDeskCueImage(WizardDirValue) do
  begin
    if WizardSilent then
      Abort;
    if MsgBox(ExpandConstant('{cm:UpdateImageBusy}'), mbError, MB_RETRYCANCEL) <> IDRETRY then
      Abort;
  end;
#ifdef DeskCueHasShellExtension
  while not PrepareShellExtension do
  begin
    Log('DeskCue shell extension unavailable before main image replacement.');
    if WizardSilent then Abort;
    if MsgBox(ExpandConstant('{cm:UpdateShellBusy}'), mbError, MB_RETRYCANCEL) <> IDRETRY then Abort;
  end;
#endif
end;

<event('DeinitializeSetup')>
procedure ReleasePendingDeskCueImage;
begin
  ReleaseDeskCueImage;
#ifdef DeskCueHasShellExtension
  RestorePreviousShellExtension;
#endif
end;

// Inno treats BeforeInstall exceptions as nonfatal. Fail destination expansion
// if the main executable was skipped, before copying the remaining payload.
function VerifiedDeskCueDir(Param: string): string;
begin
  Result := ExpandConstant('{app}');
  if (not InstallingDeskCueImage) or InstalledImageVerified then
    Exit;
  ReleaseDeskCueImage;
  if CompareText(GetSHA256OfFile(AddBackslash(Result) + DeskCueLegacyExeName),
      '{#GetSHA256OfFile(MyAppReleaseDir + "\DeskCue.exe")}') <> 0 then
    RaiseException(ExpandConstant('{cm:UpdateImageBusy}'));
  InstalledImageVerified := True;
end;
