[Files]
; Keep the fixed COM registration path. The guard vacates it before Setup
; writes anything, or leaves an identical DLL in place for a repair install.
#if FileExists(MyAppReleaseDir + "\deskcue_shell_ext.dll")
#define public DeskCueHasShellExtension 1
Source: "{#MyAppReleaseDir}\deskcue_shell_ext.dll"; DestDir: "{app}"; Flags: ignoreversion onlyifdoesntexist
Source: "{#MyAppReleaseDir}\DeskCue.exe"; DestDir: "{code:VerifiedShellExtensionDir}"; Flags: ignoreversion; BeforeInstall: ReleaseDeskCueImage
#else
Source: "{#MyAppReleaseDir}\DeskCue.exe"; DestDir: "{app}"; Flags: ignoreversion; BeforeInstall: ReleaseDeskCueImage
#endif
