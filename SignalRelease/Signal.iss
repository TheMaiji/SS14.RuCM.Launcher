#ifndef ReleaseRoot
  #error "Set ReleaseRoot to the prepared Windows package directory"
#endif
[Setup]
AppId=RuCM.Signal.Launcher
AppName=RuCM SIGNAL
AppVersion={#SignalVersion}
AppPublisher=Russian Marine Corps
DefaultDirName={localappdata}\Programs\RuCM SIGNAL
DisableDirPage=yes
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=lowest
MinVersion=10.0.10240
Compression=lzma2/fast
SolidCompression=yes
OutputDir={#ReleaseRoot}
OutputBaseFilename=RuCM-SIGNAL-Windows-x64-Setup
UninstallDisplayIcon={app}\RuCm.LauncherHost.exe
ChangesAssociations=yes

[Tasks]
Name: uriassociation; Description: "Offer RuCM SIGNAL as a handler for ss14:// and ss14s:// in Windows Default Apps"; Flags: unchecked

[Files]
Source: "{#ReleaseRoot}\host\RuCm.LauncherHost.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#ReleaseRoot}\current.json"; DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "{#ReleaseRoot}\payload\*"; DestDir: "{app}\versions\v{#SignalSequence}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\RuCM SIGNAL"; Filename: "{app}\RuCm.LauncherHost.exe"; WorkingDir: "{app}"

[Registry]
Root: HKCU; Subkey: "Software\Classes\RuCM.Signal.Url"; ValueType: string; ValueData: "RuCM SIGNAL"; Tasks: uriassociation; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\RuCM.Signal.Url"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""; Tasks: uriassociation
Root: HKCU; Subkey: "Software\Classes\RuCM.Signal.Url\shell\open\command"; ValueType: string; ValueData: """{app}\RuCm.LauncherHost.exe"" ""%1"""; Tasks: uriassociation
Root: HKCU; Subkey: "Software\RuCM\Signal\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "RuCM SIGNAL"; Tasks: uriassociation; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\RuCM\Signal\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "Russian Marine Corps launcher"; Tasks: uriassociation
Root: HKCU; Subkey: "Software\RuCM\Signal\Capabilities\URLAssociations"; ValueType: string; ValueName: "ss14"; ValueData: "RuCM.Signal.Url"; Tasks: uriassociation
Root: HKCU; Subkey: "Software\RuCM\Signal\Capabilities\URLAssociations"; ValueType: string; ValueName: "ss14s"; ValueData: "RuCM.Signal.Url"; Tasks: uriassociation
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "RuCM SIGNAL"; ValueData: "Software\RuCM\Signal\Capabilities"; Tasks: uriassociation; Flags: uninsdeletevalue

[UninstallDelete]
Type: files; Name: "{app}\launch.lock"
Type: filesandordirs; Name: "{app}\versions"
Type: filesandordirs; Name: "{app}\stage-*"
