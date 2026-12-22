[Code]
const
  DeskCueProcessName = 'DeskCue.exe';
  DeskCueDataSettingsPath = '{localappdata}\DeskCue\data\settings.json';
  DeskCueDataRootBootstrapPath = '{localappdata}\DeskCue\data-root.json';
  DeskCueDefaultManagedStorageRootPath = '{%USERPROFILE}\DeskCue';
  DeskCueAppDataRootPath = '{localappdata}\DeskCue';
  DeskCueRecoveryRootPath = '{localappdata}\DeskCue-Recovery';
  // Identity Name of the Microsoft Store (MSIX) package declared in
  // src\DeskCue\Package.appxmanifest. The Store edition keeps its data inside
  // %USERPROFILE%\.deskcue (and legacy %USERPROFILE%\DeskCue\.appdata / MSIX LocalCache), separate from
  // the two data roots above, so this uninstaller never deletes Store data;
  // while the Store edition is present (or its state cannot be verified) those
  // roots are still kept as a conservative safety measure.
  DeskCueStorePackageIdentityName = 'CyberShadowX.DeskCue';
  DeskCueDirectShellSparsePackageIdentityName = 'CyberShadowX.DeskCue.Shell';
  DeskCueUnregisterSparseMsixArgument = '--unregister-shell-sparse-msix';
  DeskCueShellMenuStateFileName = 'shell-menu-state.json';
  DeskCuePendingShellImportsDirName = 'pending-shell-imports';
  DeskCueStorePackagesAncestorKey = 'Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion';
  DeskCueStorePackagesRegistryKey = 'Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages';
  DeskCueTemporaryRootPath = '{%TEMP}\DeskCue';
  DeskCueFeedbackTemporaryRootPath = '{%TEMP}\DeskCueFeedback';
  DeskCueSettingsHostTraceLogPath = '{%TEMP}\deskcue-settings-host.log';
  DeskCueJumpListCustomDestinationsPath = '{userappdata}\Microsoft\Windows\Recent\CustomDestinations\3bd2d2b294e73d6e.customDestinations-ms';
  DeskCueProductRegistryKey = 'Software\DeskCue';
  DeskCueStartupRunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  DeskCueStartupApprovedRunKey = 'Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run';
  DeskCueStartupTaskNamePrefix = 'DeskCue User Startup';
  DeskCueAppUserModelId = 'DeskCue.DeskCue';
  DeskCueAppUserModelIdRegistryKey = 'Software\Classes\AppUserModelId';
  DeskCueNotificationSettingsRegistryKey = 'Software\Microsoft\Windows\CurrentVersion\Notifications\Settings';
  DeskCueClassesClsidRegistryKey = 'Software\Classes\CLSID';
  DeskCueProtocolRegistryKey = 'Software\Classes\deskcue';
  DeskCuePurgeUserDataParameter = '/PURGEUSERDATA';
  DeskCueManagedStorageShortcutFileName = 'DeskCue Files.lnk';
  DeskCueManagedStorageShortcutDescription = 'DeskCue managed storage';
  // Three states of the Microsoft Store edition probe: not registered for the
  // current user, registered for the current user, or unverifiable. Unknown
  // is handled exactly like installed (fail closed) so shared user content is
  // never purged while the Store edition's presence is in doubt.
  StoreDeskCueStateNotInstalled = 0;
  StoreDeskCueStateInstalled = 1;
  StoreDeskCueStateUnknown = 2;

var
  PurgeDeskCueAppData: Boolean;

function DeskCueMultiByteToWideChar(
  CodePage: Cardinal;
  dwFlags: Cardinal;
  lpMultiByteStr: AnsiString;
  cbMultiByte: Integer;
  lpWideCharStr: string;
  cchWideChar: Integer): Integer;
  external 'MultiByteToWideChar@kernel32.dll stdcall';

function TrimString(Value: string): string;
begin
  Result := Trim(Value);
end;

function LoadUtf8StringFromFile(FileName: string; var Text: string): Boolean;
var
  RawBytes: AnsiString;
  WideLen: Integer;
begin
  Result := False;
  Text := '';
  if not LoadStringFromFile(FileName, RawBytes) then
    Exit;

  if (Length(RawBytes) >= 3) and
     (Ord(RawBytes[1]) = $EF) and
     (Ord(RawBytes[2]) = $BB) and
     (Ord(RawBytes[3]) = $BF) then
    Delete(RawBytes, 1, 3);

  if Length(RawBytes) = 0 then
  begin
    Result := True;
    Exit;
  end;

  WideLen := DeskCueMultiByteToWideChar(65001, 0, RawBytes, Length(RawBytes), '', 0);
  if WideLen <= 0 then
  begin
    Text := string(RawBytes);
    Result := True;
    Exit;
  end;

  SetLength(Text, WideLen);
  if DeskCueMultiByteToWideChar(65001, 0, RawBytes, Length(RawBytes), Text, WideLen) <= 0 then
    Text := string(RawBytes);
  Result := True;
end;

function TryParseHexDigit(Ch: Char; var Digit: Integer): Boolean;
begin
  if (Ch >= '0') and (Ch <= '9') then
  begin
    Digit := Ord(Ch) - Ord('0');
    Result := True;
  end
  else if (Ch >= 'a') and (Ch <= 'f') then
  begin
    Digit := 10 + (Ord(Ch) - Ord('a'));
    Result := True;
  end
  else if (Ch >= 'A') and (Ch <= 'F') then
  begin
    Digit := 10 + (Ord(Ch) - Ord('A'));
    Result := True;
  end
  else
  begin
    Digit := 0;
    Result := False;
  end;
end;

function UnescapeJsonString(Value: string): string;
var
  I: Integer;
  Len: Integer;
  NextCh: Char;
  D1, D2, D3, D4: Integer;
  CodeUnit: Integer;
begin
  Result := '';
  Len := Length(Value);
  I := 1;
  while I <= Len do
  begin
    if (Value[I] = '\') and (I < Len) then
    begin
      NextCh := Value[I + 1];
      if NextCh = '\' then
      begin
        Result := Result + '\';
        I := I + 2;
        Continue;
      end
      else if NextCh = '"' then
      begin
        Result := Result + '"';
        I := I + 2;
        Continue;
      end
      else if NextCh = '/' then
      begin
        Result := Result + '/';
        I := I + 2;
        Continue;
      end
      else if NextCh = 'n' then
      begin
        Result := Result + #10;
        I := I + 2;
        Continue;
      end
      else if NextCh = 'r' then
      begin
        Result := Result + #13;
        I := I + 2;
        Continue;
      end
      else if NextCh = 't' then
      begin
        Result := Result + #9;
        I := I + 2;
        Continue;
      end
      else if NextCh = 'b' then
      begin
        Result := Result + #8;
        I := I + 2;
        Continue;
      end
      else if NextCh = 'f' then
      begin
        Result := Result + #12;
        I := I + 2;
        Continue;
      end
      else if ((NextCh = 'u') or (NextCh = 'U')) and (I + 5 <= Len) and
              TryParseHexDigit(Value[I + 2], D1) and
              TryParseHexDigit(Value[I + 3], D2) and
              TryParseHexDigit(Value[I + 4], D3) and
              TryParseHexDigit(Value[I + 5], D4) then
      begin
        CodeUnit := (D1 shl 12) or (D2 shl 8) or (D3 shl 4) or D4;
        Result := Result + Chr(CodeUnit);
        I := I + 6;
        Continue;
      end;
    end;

    Result := Result + Value[I];
    I := I + 1;
  end;
end;

function TryReadJsonStringValue(Json: string; PropertyName: string; var Value: string): Boolean;
var
  Key: string;
  SearchOffset: Integer;
  Remaining: string;
  RelativePos: Integer;
  KeyPosition: Integer;
  ColonPosition: Integer;
  StartPosition: Integer;
  EndPosition: Integer;
  CurrentPosition: Integer;
  BackslashCount: Integer;
  Ch: string;
begin
  Result := False;
  Value := '';
  Key := '"' + PropertyName + '"';
  SearchOffset := 1;
  while SearchOffset <= Length(Json) do
  begin
    Remaining := Copy(Json, SearchOffset, MaxInt);
    RelativePos := Pos(Key, Remaining);
    if RelativePos = 0 then
      Exit;

    KeyPosition := SearchOffset + RelativePos - 1;
    ColonPosition := KeyPosition + Length(Key);
    while ColonPosition <= Length(Json) do
    begin
      Ch := Copy(Json, ColonPosition, 1);
      if (Ch = ' ') or (Ch = #9) or (Ch = #10) or (Ch = #13) then
        ColonPosition := ColonPosition + 1
      else
        Break;
    end;

    if (ColonPosition > Length(Json)) or (Copy(Json, ColonPosition, 1) <> ':') then
    begin
      SearchOffset := KeyPosition + Length(Key);
      Continue;
    end;

    StartPosition := ColonPosition + 1;
    while (StartPosition <= Length(Json)) and
          ((Copy(Json, StartPosition, 1) = ' ') or
           (Copy(Json, StartPosition, 1) = #9) or
           (Copy(Json, StartPosition, 1) = #10) or
           (Copy(Json, StartPosition, 1) = #13)) do
      StartPosition := StartPosition + 1;

    if (StartPosition > Length(Json)) or (Copy(Json, StartPosition, 1) <> '"') then
    begin
      SearchOffset := ColonPosition + 1;
      Continue;
    end;

    CurrentPosition := StartPosition + 1;
    while CurrentPosition <= Length(Json) do
    begin
      if Copy(Json, CurrentPosition, 1) = '"' then
      begin
        BackslashCount := 0;
        EndPosition := CurrentPosition - 1;
        while (EndPosition >= StartPosition + 1) and (Copy(Json, EndPosition, 1) = '\') do
        begin
          BackslashCount := BackslashCount + 1;
          EndPosition := EndPosition - 1;
        end;

        if (BackslashCount mod 2) = 0 then
        begin
          Value := UnescapeJsonString(Copy(Json, StartPosition + 1, CurrentPosition - StartPosition - 1));
          Result := True;
          Exit;
        end;
      end;

      CurrentPosition := CurrentPosition + 1;
    end;

    Exit;
  end;
end;

function TryGetCustomAppDataRootPath(var CustomRootPath: string): Boolean;
var
  BootstrapPath: string;
  Json: string;
  ConfiguredPath: string;
  TrimmedRoot: string;
begin
  Result := False;
  CustomRootPath := '';
  BootstrapPath := ExpandConstant(DeskCueDataRootBootstrapPath);
  if not FileExists(BootstrapPath) then
    Exit;

  if not LoadUtf8StringFromFile(BootstrapPath, Json) then
    Exit;

  if not TryReadJsonStringValue(Json, 'customRootPath', ConfiguredPath) then
    Exit;

  TrimmedRoot := RemoveBackslashUnlessRoot(TrimString(ConfiguredPath));
  if (Length(TrimmedRoot) <= 3) or
     (Copy(TrimmedRoot, 2, 2) <> ':\') or
     (Pos('\\', TrimmedRoot) = 1) or
     SameInstallPath(TrimmedRoot, ExpandConstant(DeskCueAppDataRootPath)) or
     SameInstallPath(TrimmedRoot, ExpandConstant('{userdesktop}')) or
     SameInstallPath(TrimmedRoot, ExpandConstant('{%USERPROFILE}')) then
    Exit;

  CustomRootPath := TrimmedRoot;
  Result := True;
end;

function GetEffectiveDataSettingsPath: string;
var
  CustomRootPath: string;
  CandidateSettingsPath: string;
begin
  Result := ExpandConstant(DeskCueDataSettingsPath);
  if TryGetCustomAppDataRootPath(CustomRootPath) then
  begin
    CandidateSettingsPath := AddBackslash(CustomRootPath) + 'data\settings.json';
    if FileExists(CandidateSettingsPath) then
      Result := CandidateSettingsPath;
  end;
end;

function GetManagedStorageRootPath: string;
var
  SettingsPath: string;
  Json: string;
  ConfiguredPath: string;
begin
  Result := ExpandConstant(DeskCueDefaultManagedStorageRootPath);
  SettingsPath := GetEffectiveDataSettingsPath;

  if not FileExists(SettingsPath) then
    Exit;

  if not LoadUtf8StringFromFile(SettingsPath, Json) then
    Exit;

  if TryReadJsonStringValue(Json, 'defaultManagedStorageRootPath', ConfiguredPath) then
  begin
    ConfiguredPath := TrimString(ConfiguredPath);
    if ConfiguredPath <> '' then
      Result := ConfiguredPath;
  end;
end;

procedure GetManagedStorageShortcutPath(var ShortcutPath: string);
var
  SettingsPath: string;
  Json: string;
  ConfiguredPath: string;
begin
  ShortcutPath := '';
  SettingsPath := GetEffectiveDataSettingsPath;

  if not FileExists(SettingsPath) then
    Exit;

  if not LoadUtf8StringFromFile(SettingsPath, Json) then
    Exit;

  if TryReadJsonStringValue(Json, 'managedStorageDesktopShortcutPath', ConfiguredPath) then
    ShortcutPath := TrimString(ConfiguredPath);
end;

function IsSafeDesktopShortcutPath(ShortcutPath: string): Boolean;
begin
  Result :=
    (ShortcutPath <> '') and
    (CompareText(ExtractFileExt(ShortcutPath), '.lnk') = 0) and
    SameInstallPath(ExtractFileDir(ShortcutPath), ExpandConstant('{userdesktop}'));
end;

function ShortcutTargetsManagedStorage(
  ShortcutPath: string;
  FolderPath: string): Boolean;
var
  TargetPath: string;
begin
  Result :=
    IsSafeDesktopShortcutPath(ShortcutPath) and
    TryReadShortcutTarget(ShortcutPath, TargetPath) and
    SameInstallPath(TargetPath, FolderPath);
end;

function FindManagedStorageShortcut(
  FolderPath: string;
  ConfiguredShortcutPath: string;
  var ShortcutPath: string): Boolean;
var
  CandidatePath: string;
  CandidateName: string;
  Number: Integer;
begin
  Result := False;
  ShortcutPath := '';

  if ShortcutTargetsManagedStorage(ConfiguredShortcutPath, FolderPath) then
  begin
    ShortcutPath := ConfiguredShortcutPath;
    Result := True;
    Exit;
  end;

  for Number := 1 to 99 do
  begin
    if Number = 1 then
      CandidateName := DeskCueManagedStorageShortcutFileName
    else
      CandidateName := 'DeskCue Files (' + IntToStr(Number) + ').lnk';

    CandidatePath := AddBackslash(ExpandConstant('{userdesktop}')) + CandidateName;
    if ShortcutTargetsManagedStorage(CandidatePath, FolderPath) then
    begin
      ShortcutPath := CandidatePath;
      Result := True;
      Exit;
    end;
  end;
end;

function GetAvailableManagedStorageShortcutPath(
  ConfiguredShortcutPath: string): string;
var
  CandidatePath: string;
  CandidateName: string;
  Number: Integer;
begin
  Result := '';
  if IsSafeDesktopShortcutPath(ConfiguredShortcutPath) and
     (not FileExists(ConfiguredShortcutPath)) and
     (not DirExists(ConfiguredShortcutPath)) then
  begin
    Result := ConfiguredShortcutPath;
    Exit;
  end;

  for Number := 1 to 99 do
  begin
    if Number = 1 then
      CandidateName := DeskCueManagedStorageShortcutFileName
    else
      CandidateName := 'DeskCue Files (' + IntToStr(Number) + ').lnk';

    CandidatePath := AddBackslash(ExpandConstant('{userdesktop}')) + CandidateName;
    if (not FileExists(CandidatePath)) and (not DirExists(CandidatePath)) then
    begin
      Result := CandidatePath;
      Exit;
    end;
  end;
end;

function CreateManagedStorageShortcut(
  ShortcutPath: string;
  FolderPath: string): Boolean;
var
  ShellObject: Variant;
  ShortcutObject: Variant;
begin
  Result := False;
  if (ShortcutPath = '') or (not DirExists(FolderPath)) then
    Exit;

  try
    ShellObject := CreateOleObject('WScript.Shell');
    ShortcutObject := ShellObject.CreateShortcut(ShortcutPath);
    ShortcutObject.TargetPath := FolderPath;
    ShortcutObject.WorkingDirectory := FolderPath;
    ShortcutObject.Description := DeskCueManagedStorageShortcutDescription;
    ShortcutObject.Save;
    Result := FileExists(ShortcutPath);
  except
    Log('DeskCue uninstall could not create the managed storage shortcut: ' + ShortcutPath);
  end;
end;

function FolderContainsManagedStorageItems(FolderPath: string): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if not DirExists(FolderPath) then
    Exit;

  if FindFirst(AddBackslash(FolderPath) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure OfferManagedStorageShortcut;
var
  FolderPath: string;
  ConfiguredShortcutPath: string;
  ExistingShortcutPath: string;
  NewShortcutPath: string;
begin
  FolderPath := GetManagedStorageRootPath;

  // The shortcut is a recovery affordance for a person watching the
  // uninstaller; silent runs have nobody to ask and must not spawn desktop
  // icons (a suppressed prompt would fall through to the default Yes).
  if UninstallSilent then
  begin
    Log('DeskCue silent uninstall skipped the managed storage shortcut offer. Managed storage root: ' + FolderPath);
    Exit;
  end;

  if not FolderContainsManagedStorageItems(FolderPath) then
    Exit;

  GetManagedStorageShortcutPath(ConfiguredShortcutPath);

  if FindManagedStorageShortcut(
       FolderPath,
       ConfiguredShortcutPath,
       ExistingShortcutPath) then
  begin
    Log('DeskCue managed storage shortcut already exists: ' + ExistingShortcutPath);
    Exit;
  end;

  if SuppressibleMsgBox(
       FmtMessage(ExpandConstant('{cm:ManagedStorageShortcutPrompt}'), [FolderPath]),
       mbConfirmation,
       MB_YESNO or MB_DEFBUTTON1,
       IDYES) <> IDYES then
  begin
    Log('DeskCue managed storage shortcut creation was declined.');
    Exit;
  end;

  NewShortcutPath := GetAvailableManagedStorageShortcutPath(ConfiguredShortcutPath);
  if CreateManagedStorageShortcut(NewShortcutPath, FolderPath) then
    Log('DeskCue uninstall created managed storage shortcut: ' + NewShortcutPath)
  else
    SuppressibleMsgBox(
      FmtMessage(ExpandConstant('{cm:ManagedStorageShortcutCreateFailed}'), [FolderPath]),
      mbError,
      MB_OK,
      IDOK);
end;

function CountFolderContents(FolderPath: string; var FileCount: Integer; var FolderCount: Integer): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  FileCount := 0;
  FolderCount := 0;

  if not DirExists(FolderPath) then
    Exit;

  Result := True;
  if FindFirst(AddBackslash(FolderPath) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
            FolderCount := FolderCount + 1
          else
            FileCount := FileCount + 1;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

function BuildManagedStorageSummary(FolderPath: string): string;
var
  FindRec: TFindRec;
  DisplayedCount: Integer;
  ItemLine: string;
begin
  Result := '';
  DisplayedCount := 0;

  if FindFirst(AddBackslash(FolderPath) + '*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          if DisplayedCount < 12 then
          begin
            if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then
              ItemLine := '  ' + ExpandConstant('{cm:FolderItem}') + ' ' + FindRec.Name
            else
              ItemLine := '  ' + ExpandConstant('{cm:FileItem}') + ' ' + FindRec.Name;

            Result := Result + ItemLine + #13#10;
          end;

          DisplayedCount := DisplayedCount + 1;
        end;
      until FindNext(FindRec) = False;
    finally
      FindClose(FindRec);
    end;
  end;

  if DisplayedCount > 12 then
    Result := Result + '  ' + FmtMessage(ExpandConstant('{cm:MoreItems}'), [IntToStr(DisplayedCount - 12)]) + #13#10;
end;

function ConfirmManagedStoragePreserved: Boolean;
var
  FolderPath: string;
  FileCount: Integer;
  FolderCount: Integer;
  Summary: string;
  MessageText: string;
begin
  Result := True;
  FolderPath := GetManagedStorageRootPath;

  if not CountFolderContents(FolderPath, FileCount, FolderCount) then
    Exit;

  if (FileCount = 0) and (FolderCount = 0) then
    Exit;

  // Silent runs (including QuietUninstallString = /SILENT without
  // /SUPPRESSMSGBOXES) have no interactive user to confirm this notice and
  // never delete managed storage anyway.
  if UninstallSilent then
  begin
    Log('DeskCue silent uninstall preserved non-empty managed storage folder: ' + FolderPath);
    Exit;
  end;

  Summary := BuildManagedStorageSummary(FolderPath);
  MessageText :=
    ExpandConstant('{cm:ConfirmStorageTitle}') + ':' + #13#10 +
    FolderPath + #13#10#13#10 +
    FmtMessage(ExpandConstant('{cm:ConfirmStorageBody}'), [IntToStr(FolderCount), IntToStr(FileCount)]) + #13#10#13#10 +
    Summary +
    ExpandConstant('{cm:ConfirmStorageFooter}');

  Result := SuppressibleMsgBox(
    MessageText,
    mbConfirmation,
    MB_YESNO or MB_DEFBUTTON2,
    IDYES) = IDYES;
end;

function HasUninstallParameter(ParameterName: string): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
  begin
    if CompareText(ParamStr(Index), ParameterName) = 0 then
    begin
      Result := True;
      Exit;
    end;
  end;
end;

function ProbeStoreDeskCueRegistryKey(
  RootKey: Integer;
  SubKeyName: string;
  VerifiedAncestorKey: string): Integer;
var
  PackageNames: TArrayOfString;
  ChildNames: TArrayOfString;
  PackagePrefix: string;
  PackageName: string;
  CurrentKey: string;
  Remaining: string;
  Segment: string;
  SeparatorPos: Integer;
  FoundChild: Boolean;
  Index: Integer;
begin
  Result := StoreDeskCueStateUnknown;
  if RegGetSubkeyNames(RootKey, SubKeyName, PackageNames) then
  begin
    PackagePrefix := DeskCueStorePackageIdentityName + '_';
    for Index := 0 to GetArrayLength(PackageNames) - 1 do
    begin
      PackageName := PackageNames[Index];
      if (CompareText(PackageName, DeskCueStorePackageIdentityName) = 0) or
         (CompareText(Copy(PackageName, 1, Length(PackagePrefix)), PackagePrefix) = 0) then
      begin
        Result := StoreDeskCueStateInstalled;
        Log('DeskCue uninstall detected the Microsoft Store edition for the current user: ' + PackageName);
        Exit;
      end;
    end;

    Result := StoreDeskCueStateNotInstalled;
    Log('DeskCue uninstall found no Microsoft Store edition for the current user.');
    Exit;
  end;

  // On fresh local accounts or IoT/Enterprise builds where AppXSvc exists but
  // no AppX package was ever registered in this profile, AppModel\Repository\Packages
  // may not be created yet. Verify ancestor readability so genuine absence reports
  // NotInstalled while ACL/hive failures stay Unknown (fail closed).
  if (VerifiedAncestorKey <> '') and
     (Length(SubKeyName) > Length(VerifiedAncestorKey) + 1) and
     (CompareText(Copy(SubKeyName, 1, Length(VerifiedAncestorKey) + 1), VerifiedAncestorKey + '\') = 0) then
  begin
    CurrentKey := VerifiedAncestorKey;
    Remaining := Copy(SubKeyName, Length(VerifiedAncestorKey) + 2, MaxInt);
    while Remaining <> '' do
    begin
      SeparatorPos := Pos('\', Remaining);
      if SeparatorPos > 0 then
      begin
        Segment := Copy(Remaining, 1, SeparatorPos - 1);
        Remaining := Copy(Remaining, SeparatorPos + 1, MaxInt);
      end
      else
      begin
        Segment := Remaining;
        Remaining := '';
      end;

      if not RegGetSubkeyNames(RootKey, CurrentKey, ChildNames) then
        Exit;

      FoundChild := False;
      for Index := 0 to GetArrayLength(ChildNames) - 1 do
      begin
        if CompareText(ChildNames[Index], Segment) = 0 then
        begin
          FoundChild := True;
          Break;
        end;
      end;

      if not FoundChild then
      begin
        Result := StoreDeskCueStateNotInstalled;
        Log('DeskCue uninstall confirmed AppModel repository subkey "' + Segment + '" is absent for the current user; no Microsoft Store edition is installed.');
        Exit;
      end;

      CurrentKey := CurrentKey + '\' + Segment;
    end;
  end;
end;

function GetStoreDeskCueInstallState: Integer;
begin
  // Three-state probe for the Microsoft Store edition. The Store edition
  // stores its data in its own MSIX LocalCache, not in the data roots this
  // uninstaller manages, so the result only decides whether the direct
  // edition's data may be purged. Enumerating HKCU AppModel\Repository\Packages
  // inspects only packages registered for the current user without spawning any
  // external child process: purging only happens outside admin install mode
  // (see InitializeUninstall), and even an all-users uninstaller is elevated
  // from the initiating user's session, so that user's package registration is
  // the one that matters. A failed registry enumeration never silently becomes
  // "not installed": systems without the AppX platform are short-circuited by
  // the pre-check below, and every other failure stays Unknown (fail closed).
  Result := StoreDeskCueStateUnknown;

  // Platform pre-check, using only native Inno Setup calls so no extra
  // process is spawned. LTSC and stripped-down Windows ship without the AppX
  // platform: with neither the %WINDIR%\System32\WindowsApps directory nor
  // the AppXSvc service present, no Store edition can be installed at all,
  // so the purge may proceed. On an AppX-capable system where the package
  // repository cannot be enumerated, the state stays Unknown and callers fail closed.
  if (not DirExists(ExpandConstant('{win}\System32\WindowsApps'))) and
     (not DirExists(ExpandConstant('{commonpf}\WindowsApps'))) and
     (not RegKeyExists(HKEY_LOCAL_MACHINE, 'SYSTEM\CurrentControlSet\Services\AppXSvc')) then
  begin
    Result := StoreDeskCueStateNotInstalled;
    Log('DeskCue uninstall found no AppX platform (WindowsApps directory and AppXSvc service are absent); the Microsoft Store edition cannot be installed.');
    Exit;
  end;

  Result := ProbeStoreDeskCueRegistryKey(
    HKEY_CURRENT_USER,
    DeskCueStorePackagesRegistryKey,
    DeskCueStorePackagesAncestorKey);
  if Result = StoreDeskCueStateUnknown then
    Log('DeskCue uninstall could not verify the Microsoft Store edition on an AppX-capable system; treating it as installed to protect user data.');
end;

function ChooseAppDataRemoval: Boolean;
var
  Choice: Integer;
  DataPaths: string;
  CustomRootPath: string;
  ButtonLabels: TArrayOfString;
begin
  Result := False;
  PurgeDeskCueAppData := HasUninstallParameter(DeskCuePurgeUserDataParameter);
  if PurgeDeskCueAppData then
  begin
    case GetStoreDeskCueInstallState of
      StoreDeskCueStateInstalled:
        begin
          PurgeDeskCueAppData := False;
          Log('DeskCue uninstall skipped the /PURGEUSERDATA purge because the Microsoft Store edition is still installed for this user.');
          // Interactive callers deserve the same explanation the Unknown
          // branch gets; silent runs suppress this automatically.
          if not UninstallSilent then
            SuppressibleMsgBox(
              ExpandConstant('{cm:StoreEditionDataPreserved}'),
              mbInformation,
              MB_OK,
              IDOK);
        end;
      StoreDeskCueStateUnknown:
        begin
          PurgeDeskCueAppData := False;
          Log('DeskCue uninstall skipped the /PURGEUSERDATA purge because the Microsoft Store edition state could not be verified.');
          if not UninstallSilent then
            SuppressibleMsgBox(
              ExpandConstant('{cm:StoreEditionStateUnknown}'),
              mbInformation,
              MB_OK,
              IDOK);
        end;
    else
      Log('DeskCue uninstall will purge application data because /PURGEUSERDATA was specified.');
    end;
    Result := True;
    Exit;
  end;

  // QuietUninstallString passes /SILENT without /SUPPRESSMSGBOXES; never block
  // background/winget uninstalls on a modal TaskDialog when /PURGEUSERDATA was
  // not requested.
  if UninstallSilent then
  begin
    PurgeDeskCueAppData := False;
    Log('DeskCue silent uninstall will preserve application data and recovery snapshots.');
    Result := True;
    Exit;
  end;

  DataPaths :=
    ExpandConstant(DeskCueAppDataRootPath) + #13#10 +
    ExpandConstant(DeskCueRecoveryRootPath);
  if TryGetCustomAppDataRootPath(CustomRootPath) and DirExists(CustomRootPath) then
    DataPaths := DataPaths + #13#10 + CustomRootPath;
  ButtonLabels := [
    ExpandConstant('{cm:KeepAppDataButton}'),
    ExpandConstant('{cm:RemoveAppDataButton}')];
  Choice := SuppressibleTaskDialogMsgBox(
    ExpandConstant('{cm:AppDataChoiceTitle}'),
    FmtMessage(ExpandConstant('{cm:ConfirmRemoveAppData}'), [DataPaths]),
    mbConfirmation,
    MB_YESNOCANCEL,
    ButtonLabels,
    0,
    IDYES);

  case Choice of
    IDYES:
      begin
        PurgeDeskCueAppData := False;
        Log('DeskCue uninstall will preserve application data and recovery snapshots.');
        Result := True;
      end;
    IDNO:
      begin
        case GetStoreDeskCueInstallState of
          StoreDeskCueStateInstalled:
            begin
              PurgeDeskCueAppData := False;
              Log('DeskCue uninstall preserved application data because the Microsoft Store edition is still installed for this user.');
              SuppressibleMsgBox(
                ExpandConstant('{cm:StoreEditionDataPreserved}'),
                mbInformation,
                MB_OK,
                IDOK);
            end;
          StoreDeskCueStateUnknown:
            begin
              PurgeDeskCueAppData := False;
              Log('DeskCue uninstall preserved application data because the Microsoft Store edition state could not be verified.');
              SuppressibleMsgBox(
                ExpandConstant('{cm:StoreEditionStateUnknown}'),
                mbInformation,
                MB_OK,
                IDOK);
            end;
        else
          begin
            PurgeDeskCueAppData := True;
            Log('DeskCue uninstall will permanently remove application data and recovery snapshots.');
          end;
        end;
        Result := True;
      end;
    else
      Log('DeskCue uninstall was cancelled at the application data choice.');
  end;
end;

procedure StopDeskCueProcess;
begin
  Log('正在停止 DeskCue 进程。');
  if StopDeskCueProcessesAtPath(ExpandConstant('{app}')) then
    // The uninstaller does not run Restart Manager, so give the killed
    // processes a beat to release their file handles before DelTree.
    Sleep(1500)
  else
    Log('DeskCue uninstall could not stop only the current installation processes.');
end;

function IsOwnedStartupExecutableName(FileName: string): Boolean;
begin
  Result :=
    (CompareText(FileName, DeskCueProcessName) = 0) or
    (CompareText(FileName, 'DeskCue.Settings.exe') = 0) or
    (CompareText(FileName, 'DeskCue.Updater.exe') = 0);
end;

function ShortcutTargetsCurrentInstall(ShortcutPath: string): Boolean;
var
  TargetPath: string;
begin
  Result :=
    TryReadShortcutTarget(ShortcutPath, TargetPath) and
    SameInstallPath(ExtractFileDir(TargetPath), ExpandConstant('{app}')) and
    IsOwnedStartupExecutableName(ExtractFileName(TargetPath));
end;

procedure RemoveStartupRunForRoot(
  RootKey: Integer;
  RunKey: string;
  ApprovedKey: string;
  ScopeLabel: string;
  AllowOrphanApprovedCleanup: Boolean);
var
  Value: string;
  StartupExecutablePath: string;
begin
  if RegQueryStringValue(RootKey, RunKey, 'DeskCue', Value) then
  begin
    StartupExecutablePath := ExtractExecutablePath(Value);
    if SameInstallPath(ExtractFileDir(StartupExecutablePath), ExpandConstant('{app}')) and
       IsOwnedStartupExecutableName(ExtractFileName(StartupExecutablePath)) and
       RegDeleteValue(RootKey, RunKey, 'DeskCue') then
    begin
      RegDeleteValue(RootKey, ApprovedKey, 'DeskCue');
      Log('DeskCue uninstall removed startup registry entry (' + ScopeLabel + ').');
    end
    else
      Log('DeskCue uninstall preserved startup registry entry owned by another DeskCue installation (' + ScopeLabel + ').');
  end
  else if AllowOrphanApprovedCleanup and PurgeDeskCueAppData then
    RegDeleteValue(RootKey, ApprovedKey, 'DeskCue');
end;

procedure RemoveOwnedStartupShortcut(ShortcutPath: string; ScopeLabel: string);
begin
  if ShortcutTargetsCurrentInstall(ShortcutPath) then
  begin
    if DeleteFile(ShortcutPath) then
      Log('DeskCue uninstall removed legacy startup shortcut (' + ScopeLabel + ').')
    else
      Log('DeskCue uninstall failed to remove legacy startup shortcut (' + ScopeLabel + ').');
  end;
end;

procedure RemoveStartupRegistryEntry;
var
  UserSids: TArrayOfString;
  Index: Integer;
  Sid: string;
begin
  RemoveStartupRunForRoot(
    HKEY_CURRENT_USER,
    DeskCueStartupRunKey,
    DeskCueStartupApprovedRunKey,
    'HKCU',
    True);

  if IsAdminInstallMode and RegGetSubkeyNames(HKEY_USERS, '', UserSids) then
  begin
    for Index := 0 to GetArrayLength(UserSids) - 1 do
    begin
      Sid := UserSids[Index];
      if IsLoadedUserAccountSid(Sid) then
      begin
        RemoveStartupRunForRoot(
          HKEY_USERS,
          Sid + '\' + DeskCueStartupRunKey,
          Sid + '\' + DeskCueStartupApprovedRunKey,
          'HKU\' + Sid,
          False);
      end;
    end;
  end;

  // Also remove ownership-checked legacy startup folder shortcuts.
  RemoveOwnedStartupShortcut(ExpandConstant('{userstartup}\DeskCue.lnk'), 'user');
  if IsAdminInstallMode then
    RemoveOwnedStartupShortcut(ExpandConstant('{commonstartup}\DeskCue.lnk'), 'common');
end;

function IsDeskCueStartupTaskName(TaskName: string): Boolean;
begin
  Result :=
    (CompareText(TaskName, DeskCueStartupTaskNamePrefix) = 0) or
    (Pos(Uppercase(DeskCueStartupTaskNamePrefix + '-'), Uppercase(TaskName)) = 1);
end;

procedure RemoveStartupScheduledTasks;
var
  ScheduleService: Variant;
  RootFolder: Variant;
  RegisteredTasks: Variant;
  RegisteredTask: Variant;
  TaskDefinition: Variant;
  Actions: Variant;
  Action: Variant;
  ActionPath: string;
  TaskName: string;
  TaskIndex: Integer;
begin
  try
    ScheduleService := CreateOleObject('Schedule.Service');
    ScheduleService.Connect;
    RootFolder := ScheduleService.GetFolder('\');
    RegisteredTasks := RootFolder.GetTasks(1);

    for TaskIndex := RegisteredTasks.Count downto 1 do
    begin
      try
        RegisteredTask := RegisteredTasks.Item(TaskIndex);
        TaskName := RegisteredTask.Name;
        if IsDeskCueStartupTaskName(TaskName) then
        begin
          TaskDefinition := RegisteredTask.Definition;
          Actions := TaskDefinition.Actions;

          if Actions.Count < 1 then
            Log('DeskCue uninstall preserved a startup task with no executable action: ' + TaskName)
          else
          begin
            Action := Actions.Item(1);
            ActionPath := UnquoteExecutablePath(Action.Path);
            if SameInstallPath(ExtractFileDir(ActionPath), ExpandConstant('{app}')) and
               IsOwnedStartupExecutableName(ExtractFileName(ActionPath)) then
            begin
              RootFolder.DeleteTask(TaskName, 0);
              Log('DeskCue uninstall removed startup scheduled task: ' + TaskName);
            end
            else
              Log('DeskCue uninstall preserved a startup task owned by another DeskCue installation: ' + TaskName);
          end;
        end;
      except
        Log('DeskCue uninstall skipped a startup scheduled task that could not be inspected.');
      end;
    end;
  except
    Log('DeskCue startup scheduled tasks could not be fully inspected.');
  end;
end;

procedure RemoveTaskbarPinnedShortcut;
var
  TaskbarPinnedDir: string;
  Path: string;
  FindRec: TFindRec;
begin
  TaskbarPinnedDir := ExpandConstant('{userappdata}\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar');
  Path := AddBackslash(TaskbarPinnedDir) + 'DeskCue.lnk';
  if ShortcutTargetsCurrentInstall(Path) then
  begin
    if DeleteFile(Path) then
      Log('DeskCue uninstall removed taskbar pinned shortcut.')
    else
      Log('DeskCue uninstall failed to remove taskbar pinned shortcut.');
  end;

  if DirExists(TaskbarPinnedDir) and FindFirst(AddBackslash(TaskbarPinnedDir) + '*.lnk', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
        begin
          Path := AddBackslash(TaskbarPinnedDir) + FindRec.Name;
          if ShortcutTargetsCurrentInstall(Path) then
          begin
            if DeleteFile(Path) then
              Log('DeskCue uninstall removed taskbar pinned shortcut: ' + FindRec.Name)
            else
              Log('DeskCue uninstall failed to remove taskbar pinned shortcut: ' + FindRec.Name);
          end;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

procedure RemoveAppCompatFlagForRootAndExe(RootKey: Integer; ExePath: string);
var
  Value: string;
begin
  if RegQueryStringValue(RootKey, DeskCueAppCompatLayersKey, ExePath, Value) then
  begin
    if RegDeleteValue(RootKey, DeskCueAppCompatLayersKey, ExePath) then
      Log('DeskCue uninstall removed AppCompat value: ' + ExePath)
    else
      Log('DeskCue uninstall failed to remove AppCompat value: ' + ExePath);
  end;
end;

procedure RemoveAppCompatFlag;
var
  ExePath: string;
  SettingsExePath: string;
begin
  ExePath := ExpandConstant('{app}\DeskCue.exe');
  SettingsExePath := ExpandConstant('{app}\DeskCue.Settings.exe');
  RemoveAppCompatFlagForRootAndExe(HKEY_CURRENT_USER, ExePath);
  RemoveAppCompatFlagForRootAndExe(HKEY_CURRENT_USER, SettingsExePath);
  if IsAdminInstallMode then
  begin
    RemoveAppCompatFlagForRootAndExe(HKEY_LOCAL_MACHINE, ExePath);
    RemoveAppCompatFlagForRootAndExe(HKEY_LOCAL_MACHINE, SettingsExePath);
  end;
end;

function DeleteExpectedDirectory(
  Path: string;
  ExpectedPath: string;
  ExpectedLeafName: string): Boolean;
begin
  Result := False;
  if (not SameInstallPath(Path, ExpectedPath)) or
     (CompareText(
        ExtractFileName(RemoveBackslashUnlessRoot(Path)),
        ExpectedLeafName) <> 0) then
  begin
    Log('DeskCue uninstall refused to delete an unexpected directory: ' + Path);
    Exit;
  end;

  Result := True;
  if DirExists(Path) then
  begin
    Result := DelTree(Path, True, True, True);
    if Result then
      Log('DeskCue uninstall removed directory: ' + Path)
    else
      Log('DeskCue uninstall could not completely remove directory: ' + Path);
  end;
end;

procedure AppendFailedCleanupPath(var FailedPaths: string; Path: string);
begin
  if FailedPaths <> '' then
    FailedPaths := FailedPaths + #13#10;
  FailedPaths := FailedPaths + Path;
end;

procedure RemoveCustomAppDataRootIfOwned(CustomRootPath: string; var FailedPaths: string);
var
  DataDir: string;
  BackupsDir: string;
  CacheDir: string;
  FindRec: TFindRec;
  LogFilePath: string;
begin
  if (CustomRootPath = '') or (not DirExists(CustomRootPath)) then
    Exit;

  DataDir := AddBackslash(CustomRootPath) + 'data';
  if not FileExists(AddBackslash(DataDir) + 'settings.json') then
    Exit;

  if DirExists(DataDir) and (not DelTree(DataDir, True, True, True)) then
    AppendFailedCleanupPath(FailedPaths, DataDir);

  BackupsDir := AddBackslash(CustomRootPath) + 'backups';
  if DirExists(BackupsDir) then
    DelTree(BackupsDir, True, True, True);

  CacheDir := AddBackslash(CustomRootPath) + 'cache';
  if DirExists(CacheDir) then
    DelTree(CacheDir, True, True, True);

  if DirExists(AddBackslash(CustomRootPath) + DeskCuePendingShellImportsDirName) then
    DelTree(AddBackslash(CustomRootPath) + DeskCuePendingShellImportsDirName, True, True, True);
  if FileExists(AddBackslash(CustomRootPath) + DeskCueShellMenuStateFileName) then
    DeleteFile(AddBackslash(CustomRootPath) + DeskCueShellMenuStateFileName);

  if FindFirst(AddBackslash(CustomRootPath) + 'DeskCue*.log', FindRec) then
  begin
    try
      repeat
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) = 0 then
        begin
          LogFilePath := AddBackslash(CustomRootPath) + FindRec.Name;
          DeleteFile(LogFilePath);
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;

  RemoveDir(CustomRootPath);
end;

procedure RemoveDeskCueDataDirectories;
var
  AppDataPath: string;
  CustomAppDataPath: string;
  HasCustomAppData: Boolean;
  RecoveryPath: string;
  TemporaryPath: string;
  FeedbackTemporaryPath: string;
  SettingsHostTraceLog: string;
  JumpListPath: string;
  FailedPaths: string;
begin
  FailedPaths := '';
  TemporaryPath := ExpandConstant(DeskCueTemporaryRootPath);
  if not DeleteExpectedDirectory(
      TemporaryPath,
      ExpandConstant(DeskCueTemporaryRootPath),
      'DeskCue') then
    AppendFailedCleanupPath(FailedPaths, TemporaryPath);

  FeedbackTemporaryPath := ExpandConstant(DeskCueFeedbackTemporaryRootPath);
  DeleteExpectedDirectory(
    FeedbackTemporaryPath,
    ExpandConstant(DeskCueFeedbackTemporaryRootPath),
    'DeskCueFeedback');

  SettingsHostTraceLog := ExpandConstant(DeskCueSettingsHostTraceLogPath);
  if FileExists(SettingsHostTraceLog) then
    DeleteFile(SettingsHostTraceLog);

  if PurgeDeskCueAppData then
  begin
    HasCustomAppData := TryGetCustomAppDataRootPath(CustomAppDataPath);
    AppDataPath := ExpandConstant(DeskCueAppDataRootPath);
    RecoveryPath := ExpandConstant(DeskCueRecoveryRootPath);
    if not DeleteExpectedDirectory(
        AppDataPath,
        ExpandConstant(DeskCueAppDataRootPath),
        'DeskCue') then
      AppendFailedCleanupPath(FailedPaths, AppDataPath);
    if not DeleteExpectedDirectory(
        RecoveryPath,
        ExpandConstant(DeskCueRecoveryRootPath),
        'DeskCue-Recovery') then
      AppendFailedCleanupPath(FailedPaths, RecoveryPath);
    if HasCustomAppData then
      RemoveCustomAppDataRootIfOwned(CustomAppDataPath, FailedPaths);

    // Remove the JumpList custom-destinations file only when no other DeskCue
    // installation still owns the shared DeskCue.DeskCue AUMID registration.
    if not RegKeyExists(
         HKEY_CURRENT_USER,
         DeskCueAppUserModelIdRegistryKey + '\' + DeskCueAppUserModelId) then
    begin
      JumpListPath := ExpandConstant(DeskCueJumpListCustomDestinationsPath);
      if FileExists(JumpListPath) then
        DeleteFile(JumpListPath);
    end;

    // The product registry key carries the installer language and install
    // state a re-install may want; it is purge data, so it belongs inside
    // the purge branch. Outside it, a "keep app data" uninstall deleted it
    // unconditionally (the admin branch never did — asymmetric).
    if RegKeyExists(HKEY_CURRENT_USER, DeskCueProductRegistryKey) and
       not RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, DeskCueProductRegistryKey) then
      Log('DeskCue uninstall could not remove the DeskCue product registry key.');
  end;

  if FailedPaths <> '' then
    SuppressibleMsgBox(
      FmtMessage(ExpandConstant('{cm:AppDataCleanupFailed}'), [FailedPaths]),
      mbError,
      MB_OK,
      IDOK);
end;

function NotificationRegistrationTargetsCurrentInstall(ActivatorId: string): Boolean;
var
  LocalServerPath: string;
  ExecutablePath: string;
begin
  Result := False;
  if ActivatorId = '' then
    Exit;

  if not RegQueryStringValue(
      HKEY_CURRENT_USER,
      DeskCueClassesClsidRegistryKey + '\' + ActivatorId + '\LocalServer32',
      '',
      LocalServerPath) then
    Exit;

  ExecutablePath := ExtractExecutablePath(LocalServerPath);
  Result :=
    SameInstallPath(ExtractFileDir(ExecutablePath), ExpandConstant('{app}')) and
    (CompareText(ExtractFileName(ExecutablePath), DeskCueProcessName) = 0);
end;

function RemoveOwnedNotificationActivators(CurrentActivatorId: string): Boolean;
var
  ClsidNames: TArrayOfString;
  Index: Integer;
  CandidateId: string;
begin
  Result := False;
  if (CurrentActivatorId <> '') and
     NotificationRegistrationTargetsCurrentInstall(CurrentActivatorId) then
  begin
    if RegDeleteKeyIncludingSubkeys(
         HKEY_CURRENT_USER,
         DeskCueClassesClsidRegistryKey + '\' + CurrentActivatorId) then
      Result := True;
  end;

  if RegGetSubkeyNames(
       HKEY_CURRENT_USER,
       DeskCueClassesClsidRegistryKey,
       ClsidNames) then
  begin
    for Index := 0 to GetArrayLength(ClsidNames) - 1 do
    begin
      CandidateId := ClsidNames[Index];
      if (CandidateId <> '') and
         NotificationRegistrationTargetsCurrentInstall(CandidateId) then
      begin
        if RegDeleteKeyIncludingSubkeys(
             HKEY_CURRENT_USER,
             DeskCueClassesClsidRegistryKey + '\' + CandidateId) then
          Result := True;
      end;
    end;
  end;
end;

procedure RemoveNotificationRegistration;
var
  AppUserModelKey: string;
  ActivatorId: string;
  IconPath: string;
  PathAppUserModelId: string;
  HasAppUserModelKey: Boolean;
  RemovedOwnedActivator: Boolean;
  OwnsRegistration: Boolean;
begin
  AppUserModelKey := DeskCueAppUserModelIdRegistryKey + '\' + DeskCueAppUserModelId;
  HasAppUserModelKey := RegKeyExists(HKEY_CURRENT_USER, AppUserModelKey);
  ActivatorId := '';
  IconPath := '';
  if HasAppUserModelKey then
  begin
    RegQueryStringValue(HKEY_CURRENT_USER, AppUserModelKey, 'CustomActivator', ActivatorId);
    RegQueryStringValue(HKEY_CURRENT_USER, AppUserModelKey, 'IconUri', IconPath);
  end;

  if ActivatorId <> '' then
    OwnsRegistration := NotificationRegistrationTargetsCurrentInstall(ActivatorId)
  else
    OwnsRegistration := False;

  RemovedOwnedActivator := RemoveOwnedNotificationActivators(ActivatorId);
  if (ActivatorId = '') and
     (RemovedOwnedActivator or (HasAppUserModelKey and PurgeDeskCueAppData)) then
    OwnsRegistration := True;

  if IconPath = '' then
    IconPath := ExpandConstant(
      '{localappdata}\Microsoft\WindowsAppSDK\DeskCue.DeskCue.png');

  PathAppUserModelId := ExpandConstant('{app}\' + DeskCueProcessName);
  StringChangeEx(PathAppUserModelId, '\', '.', True);
  RegDeleteKeyIncludingSubkeys(
    HKEY_CURRENT_USER,
    DeskCueAppUserModelIdRegistryKey + '\' + PathAppUserModelId);

  PathAppUserModelId := ExpandConstant('{app}\DeskCue.Settings.exe');
  StringChangeEx(PathAppUserModelId, '\', '.', True);
  RegDeleteKeyIncludingSubkeys(
    HKEY_CURRENT_USER,
    DeskCueAppUserModelIdRegistryKey + '\' + PathAppUserModelId);

  if OwnsRegistration then
  begin
    if ActivatorId <> '' then
      RegDeleteKeyIncludingSubkeys(
        HKEY_CURRENT_USER,
        DeskCueClassesClsidRegistryKey + '\' + ActivatorId);
    RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, AppUserModelKey);
    RegDeleteKeyIncludingSubkeys(
      HKEY_CURRENT_USER,
      DeskCueNotificationSettingsRegistryKey + '\' + DeskCueAppUserModelId);

    if (IconPath <> '') and
       SameInstallPath(
         ExtractFileDir(IconPath),
         ExpandConstant('{localappdata}\Microsoft\WindowsAppSDK')) then
      DeleteFile(IconPath);

    Log('DeskCue uninstall removed the notification registration owned by this installation.');
  end
  else if RemovedOwnedActivator then
    Log('DeskCue uninstall removed stale notification activator CLSID(s) for this installation and preserved active registration owned by another DeskCue executable.')
  else if ActivatorId <> '' then
    Log('DeskCue uninstall preserved a notification registration owned by another DeskCue executable.');
end;

procedure RemoveDeskCueProtocolRegistration;
var
  CommandKey: string;
  CommandValue: string;
  ExecutablePath: string;
begin
  CommandKey := DeskCueProtocolRegistryKey + '\shell\open\command';
  if not RegQueryStringValue(HKEY_CURRENT_USER, CommandKey, '', CommandValue) then
    Exit;

  ExecutablePath := ExtractExecutablePath(CommandValue);
  if SameInstallPath(ExtractFileDir(ExecutablePath), ExpandConstant('{app}')) and
     (CompareText(ExtractFileName(ExecutablePath), DeskCueProcessName) = 0) then
  begin
    if RegDeleteKeyIncludingSubkeys(HKEY_CURRENT_USER, DeskCueProtocolRegistryKey) then
      Log('DeskCue uninstall removed per-user deskcue:// protocol registration.')
    else
      Log('DeskCue uninstall failed to remove per-user deskcue:// protocol registration.');
  end
  else
    Log('DeskCue uninstall preserved per-user deskcue:// protocol registration owned by another DeskCue executable.');
end;

function CurrentProfileHasDeskCueData: Boolean;
begin
  Result :=
    FileExists(GetEffectiveDataSettingsPath) or
    FileExists(ExpandConstant(DeskCueDataSettingsPath)) or
    DirExists(ExpandConstant(DeskCueAppDataRootPath)) or
    DirExists(ExpandConstant(DeskCueRecoveryRootPath));
end;

function InitializeUninstall: Boolean;
var
  HasProfileSettings: Boolean;
begin
  if IsAdminInstallMode then
  begin
    // A machine-wide uninstaller can run under a different administrator
    // account from the person who started it. Never interpret that elevated
    // account's LocalAppData as the data of every DeskCue user.
    PurgeDeskCueAppData := False;
    // The usual split-token elevation keeps the initiating user's profile, so
    // existing DeskCue profile directories (or settings.json) prove this
    // account used DeskCue and can choose whether to keep or purge its data.
    // Only offer the managed-storage shortcut when settings.json exists so an
    // elevated admin account without DeskCue settings never guesses another
    // user's default storage path.
    if CurrentProfileHasDeskCueData then
    begin
      HasProfileSettings := FileExists(GetEffectiveDataSettingsPath);
      if FileExists(ExpandConstant(DeskCueDataSettingsPath)) then
        HasProfileSettings := True;
      if HasProfileSettings then
      begin
        Result := ConfirmManagedStoragePreserved;
        if not Result then
          Log('DeskCue uninstall aborted: the user cancelled at the non-empty managed storage confirmation.')
        else
          OfferManagedStorageShortcut;
      end
      else
        Result := True;

      if Result then
        Result := ChooseAppDataRemoval;
    end
    else
    begin
      Log('DeskCue all-users uninstall will preserve every user profile''s application data.');
      Log('DeskCue all-users uninstall skipped the managed storage shortcut offer because the current account has no DeskCue profile data.');
      Result := True;
    end;
  end
  else
  begin
    Result := ConfirmManagedStoragePreserved;
    if not Result then
      Log('DeskCue uninstall aborted: the user cancelled at the non-empty managed storage confirmation.')
    else
      OfferManagedStorageShortcut;
    if Result then
      Result := ChooseAppDataRemoval;
  end;
end;

procedure RemoveDirectShellSparsePackage;
var
  ExePath: string;
  Params: string;
  ResultCode: Integer;
begin
  if (not DirExists(ExpandConstant('{win}\System32\WindowsApps'))) and
     (not DirExists(ExpandConstant('{commonpf}\WindowsApps'))) and
     (not RegKeyExists(HKEY_LOCAL_MACHINE, 'SYSTEM\CurrentControlSet\Services\AppXSvc')) then
    Exit;

  ExePath := ExpandConstant('{app}\' + DeskCueProcessName);
  if not FileExists(ExePath) then
    Exit;

  Params := DeskCueUnregisterSparseMsixArgument;
  if IsAdminInstallMode then
    Params := Params + ' --all-users';

  ResultCode := 0;
  if Exec(ExePath, Params, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
    Log('DeskCue uninstall unregistered Direct shell Sparse MSIX (' + DeskCueDirectShellSparsePackageIdentityName + '), exitCode=' + IntToStr(ResultCode) + '.')
  else
    Log('DeskCue uninstall skipped Direct shell Sparse MSIX cleanup, errorCode=' + IntToStr(ResultCode) + '.');
end;

procedure CleanupDirectShellContextMenuState;
var
  AppDataRoot: string;
  CustomRootPath: string;
  StatePath: string;
  QueueDir: string;
begin
  AppDataRoot := ExpandConstant(DeskCueAppDataRootPath);
  StatePath := AddBackslash(AppDataRoot) + DeskCueShellMenuStateFileName;
  QueueDir := AddBackslash(AppDataRoot) + DeskCuePendingShellImportsDirName;
  if FileExists(StatePath) then
    DeleteFile(StatePath);
  if DirExists(QueueDir) then
    DelTree(QueueDir, True, True, True);

  if TryGetCustomAppDataRootPath(CustomRootPath) and DirExists(CustomRootPath) then
  begin
    StatePath := AddBackslash(CustomRootPath) + DeskCueShellMenuStateFileName;
    QueueDir := AddBackslash(CustomRootPath) + DeskCuePendingShellImportsDirName;
    if FileExists(StatePath) then
      DeleteFile(StatePath);
    if DirExists(QueueDir) then
      DelTree(QueueDir, True, True, True);
  end;
end;

procedure RemoveOwnedWidgetPackageDefault;
var
  Root: Integer;
  Current, Command, ExecutablePath: string;
begin
  if IsAdminInstallMode then Root := HKEY_LOCAL_MACHINE
  else Root := HKEY_CURRENT_USER;
  if not RegQueryStringValue(Root, DeskCueSharedWidgetExtension, '', Current) or
     (CompareText(Current, DeskCueWidgetProgId) <> 0) then Exit;
  if not RegQueryStringValue(Root,
     'Software\Classes\DeskCue.WidgetPackage\shell\open\command', '', Command) then Exit;
  ExecutablePath := ExtractExecutablePath(Command);
  if SameInstallPath(ExtractFileDir(ExecutablePath), ExpandConstant('{app}')) and
     (CompareText(ExtractFileName(ExecutablePath), DeskCueProcessName) = 0) then
    RegDeleteValue(Root, DeskCueSharedWidgetExtension, '');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    StopDeskCueProcess;
    RemoveOwnedWidgetPackageDefault;
    RemoveDirectShellSparsePackage;
#ifdef DeskCueHasShellExtension
    CleanupRetiredShellExtensions(ExpandConstant('{app}'));
#endif
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    // Scheduled tasks live outside the per-user registry and can be safely
    // removed when their executable action targets this exact installation.
    RemoveStartupScheduledTasks;

    // The usual split-token elevation keeps HKCU and LocalAppData on the
    // initiating user, and each per-user registration cleanup below is
    // owner-checked against {app}, so running them in both install modes
    // removes the initiating user's dead Run entry, taskbar pin, AppCompat
    // layer, and COM notification activator without touching another
    // DeskCue installation. RemoveDeskCueDataDirectories only purges
    // LocalAppData/DeskCue-Recovery when PurgeDeskCueAppData was explicitly
    // approved in InitializeUninstall.
    RemoveStartupRegistryEntry;
    RemoveTaskbarPinnedShortcut;
    RemoveAppCompatFlag;
    RemoveNotificationRegistration;
    RemoveDeskCueProtocolRegistration;
    CleanupDirectShellContextMenuState;
    RemoveDeskCueDataDirectories;
    if PurgeDeskCueAppData then
      Log('DeskCue uninstall removed local app data and recovery snapshots.')
    else
      Log('DeskCue uninstall kept local app data and recovery snapshots.');
  end;
end;
